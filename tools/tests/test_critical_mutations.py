import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

spec = importlib.util.spec_from_file_location("mutations", Path(__file__).resolve().parents[1] / "run_critical_mutations.py")
mutations = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mutations)


class MutationEvidenceTests(unittest.TestCase):
    def test_cli_accepts_utf8_manifests_with_and_without_bom(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "tools").mkdir()
            manifest = root / "tools/critical-mutations.json"
            for encoding in ["utf-8", "utf-8-sig"]:
                with self.subTest(encoding=encoding), \
                     patch.object(mutations, "__file__", str(root / "tools/run_critical_mutations.py")), \
                     patch("sys.argv", ["mutations", "--list-shards"]), \
                     patch("builtins.print") as output, \
                     patch.object(mutations.subprocess, "run") as build:
                    manifest.write_text(json.dumps([{"id": "example"}]), encoding=encoding)
                    self.assertEqual(0, mutations.main())
                    self.assertEqual({"include": [{"shard": 0, "count": 1}]}, json.loads(output.call_args.args[0]))
                    build.assert_not_called()
                    manifest.write_text("not json", encoding=encoding)
                    with self.assertRaises(json.JSONDecodeError):
                        mutations.main()

    def test_selected_build_targets_the_runtime_whose_results_are_checked(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)
            (path / "results.trx").write_text(self.trx("Passed"), encoding="utf-8")
            process = Mock()
            process.wait.return_value = 0
            with patch.object(mutations.subprocess, "Popen", return_value=process) as start:
                result = mutations.run_tests(path, path, "Example", 1)
            command = start.call_args.args[0]
            self.assertEqual(["dotnet", "test"], command[:2])
            self.assertEqual("net10.0", command[command.index("-f") + 1])
            self.assertIn("-p:TargetFrameworks=net10.0", command)
            self.assertIn("--no-restore", command)
            # The tests were built once for the shard; a test run must not rebuild them.
            self.assertIn("--no-build", command)
            self.assertEqual("tests/critical-mutations.runsettings", command[command.index("--settings") + 1])
            self.assertEqual("passed", result["outcome"])

    def test_library_build_recompiles_only_the_library_for_the_checked_runtime(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)
            process = Mock()
            process.wait.return_value = 0
            with patch.object(mutations.subprocess, "Popen", return_value=process) as start:
                self.assertEqual(0, mutations.build_library(path, path / "build.log", 1))
            command = start.call_args.args[0]
            self.assertEqual(["dotnet", "build", "src/OoplesFinance.StockIndicators.csproj"], command[:3])
            self.assertIn("--no-dependencies", command)
            # The shard's own warm compiler server, never a server shared with another shard.
            self.assertIn("-p:UseSharedCompilation=true", command)
            self.assertIn(f"-p:SharedCompilationId={path.name}", command)
            self.assertEqual("net10.0", command[command.index("-f") + 1])
            self.assertIn("-p:TargetFrameworks=net10.0", command)

    def make_outputs(self, root, library=b"baseline"):
        for folder in (mutations.LIBRARY_OUTPUT, mutations.TEST_OUTPUT, "baseline-library"):
            (root / folder).mkdir(parents=True, exist_ok=True)
            for name in mutations.LIBRARY_FILES:
                (root / folder / name).write_bytes(library + name.encode())
        return mutations.library_digest(root / "baseline-library")

    def test_mutant_runs_tests_against_its_own_rebuilt_library_then_restores_the_baseline(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            baseline = self.make_outputs(root)
            installed = {}

            def build(worktree, log, timeout, generator=False):
                for name in mutations.LIBRARY_FILES:
                    (worktree / mutations.LIBRARY_OUTPUT / name).write_bytes(b"mutant" + name.encode())
                return 0

            def test(worktree, out, test_filter, timeout):
                installed["digest"] = mutations.library_digest(worktree / mutations.TEST_OUTPUT)
                return {"outcome": "failed", "exitCode": 1, "seconds": 1.0}

            with patch.object(mutations, "build_library", side_effect=build), \
                 patch.object(mutations, "run_tests", side_effect=test):
                result = mutations.run_mutant(root, root / "m", {"filter": "Example"}, baseline, 60)
            self.assertNotEqual(baseline, installed["digest"])
            self.assertEqual(installed["digest"], result["libraryDigest"])
            self.assertEqual("failed", result["outcome"])
            self.assertEqual(baseline, mutations.library_digest(root / mutations.TEST_OUTPUT))

    def test_a_generator_fault_rebuilds_the_generator_without_the_shared_server(self):
        commands = []
        with tempfile.TemporaryDirectory() as directory, \
             patch.object(mutations, "run_logged", side_effect=lambda args, *rest: commands.append(args) or 0):
            path = Path(directory)
            mutations.build_library(path, path / "build.log", 1, generator=True)
            mutations.rebuild_generator(path, path / "generator.log", 1)
        self.assertNotIn("--no-dependencies", commands[0])
        self.assertIn("-p:UseSharedCompilation=false", commands[0])
        self.assertEqual(mutations.GENERATOR_PROJECT, commands[1][2])
        self.assertTrue(mutations.mutates_generator({"file": "src/SourceGeneration/IndicatorTypeGenerator.cs"}))
        self.assertFalse(mutations.mutates_generator({"file": "src/Helpers/Qqe.cs"}))

    def test_a_compiler_server_that_will_not_stop_is_reported_not_raised(self):
        worktree = Path("si-critical-example")
        for error in [mutations.subprocess.TimeoutExpired("dotnet", 120), OSError("gone")]:
            with self.subTest(error=type(error).__name__), \
                 patch.object(mutations, "_shutdown_compiler_server", side_effect=error), \
                 patch("builtins.print") as output:
                mutations.stop_compiler_server(worktree)
                self.assertIn("could not stop the compiler server", output.call_args.args[0])

    def test_installing_waits_for_a_test_host_to_release_the_library(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "source").write_bytes(b"library")
            real_copy = mutations.shutil.copy2
            calls = []

            def held_twice(source, target):
                calls.append(source)
                if len(calls) <= 2:
                    raise PermissionError(32, "The process cannot access the file because it is being used")
                return real_copy(source, target)

            with patch.object(mutations.shutil, "copy2", side_effect=held_twice), patch.object(mutations.time, "sleep") as sleep:
                mutations.copy_when_released(root / "source", root / "target")
            self.assertEqual(3, len(calls))
            self.assertEqual(2, sleep.call_count)
            self.assertEqual(b"library", (root / "target").read_bytes())

    def test_installing_still_fails_when_the_library_is_never_released(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "source").write_bytes(b"library")
            with patch.object(mutations.shutil, "copy2", side_effect=PermissionError(32, "held")), \
                    patch.object(mutations.time, "sleep"):
                with self.assertRaises(PermissionError):
                    mutations.copy_when_released(root / "source", root / "target", attempts=3)

    def test_a_changed_pdb_alone_is_not_a_changed_library(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            baseline = self.make_outputs(root)
            (root / "baseline-library" / mutations.LIBRARY_FILES[1]).write_bytes(b"other pdb")
            self.assertEqual(baseline, mutations.library_digest(root / "baseline-library"))

    def test_mutant_build_failure_or_unchanged_library_is_inconclusive_and_never_tested(self):
        for built, expected in ((1, "build-failed"), (None, "timeout"), (0, "library-unchanged")):
            with self.subTest(built=built), tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                baseline = self.make_outputs(root)
                with patch.object(mutations, "build_library", return_value=built), \
                     patch.object(mutations, "run_tests") as test:
                    result = mutations.run_mutant(root, root / "m", {"filter": "Example"}, baseline, 60)
                test.assert_not_called()
                self.assertEqual(("inconclusive", expected), (result["outcome"], result["reason"]))
                self.assertEqual(baseline, mutations.library_digest(root / mutations.TEST_OUTPUT))

    def test_selection_must_match_the_manifest_and_name_known_faults(self):
        entries = [{"id": "a"}, {"id": "b"}]
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "selection.json"
            digest = mutations.manifest_digest(entries)
            cases = [({"mode": "pull-request", "manifestSha256": digest, "mutationIds": ["b"]}, ["b"]),
                     ({"mode": "full", "manifestSha256": digest, "mutationIds": ["a", "b"]}, ["a", "b"])]
            for selection, expected in cases:
                path.write_text(json.dumps(selection), encoding="utf-8")
                loaded, chosen = mutations.load_selection(path, entries)
                self.assertEqual(selection, loaded)
                self.assertEqual(expected, [entry["id"] for entry in chosen])
            for selection in ({"mode": "pull-request", "manifestSha256": "other", "mutationIds": ["a"]},
                              {"mode": "pull-request", "manifestSha256": digest, "mutationIds": []},
                              {"mode": "pull-request", "manifestSha256": digest, "mutationIds": ["missing"]},
                              {"mode": "full", "manifestSha256": digest, "mutationIds": ["a"]}):
                path.write_text(json.dumps(selection), encoding="utf-8")
                with self.assertRaises(ValueError):
                    mutations.load_selection(path, entries)

    def test_timeout_stops_children_and_never_credits_partial_failed_tests(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)
            (path / "results.trx").write_text(self.trx("Failed"), encoding="utf-8")
            process = Mock()
            process.wait.side_effect = mutations.subprocess.TimeoutExpired("dotnet", 1)
            with patch.object(mutations.subprocess, "Popen", return_value=process), \
                 patch.object(mutations, "stop_process_tree") as stop:
                result = mutations.run_tests(path, path, "example", 1)
            stop.assert_called_once()
            self.assertIs(process, stop.call_args.args[0])
            self.assertEqual("inconclusive", result["outcome"])
            self.assertEqual("timeout", result["reason"])

    def test_missing_partial_skipped_and_malformed_evidence_is_inconclusive(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "results.trx"
            self.assertEqual("inconclusive", mutations.test_outcome(path))
            for text in ["broken", '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"/>',
                         self.trx("NotExecuted"), self.trx("Failed", total=2)]:
                path.write_text(text, encoding="utf-8")
                self.assertEqual("inconclusive", mutations.test_outcome(path))

    def test_only_completed_test_failures_count_as_failed_evidence(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "results.trx"
            for outcome, expected in [("Passed", "passed"), ("Failed", "failed")]:
                path.write_text(self.trx(outcome), encoding="utf-8")
                self.assertEqual(expected, mutations.test_outcome(path))

    def test_stale_or_ambiguous_mutation_sites_are_errors(self):
        entry = {"id": "example", "before": "old", "after": "new"}
        for source in ["absent", "old old"]:
            with self.assertRaises(ValueError):
                mutations.mutate(source, entry)
        self.assertEqual("new", mutations.mutate("old", entry))

    def test_selected_run_rejects_stale_unselected_site_before_build(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "tools").mkdir()
            (root / "source.cs").write_text("old", encoding="utf-8")
            entries = [{"id": name, "module": "test", "file": "source.cs", "before": before,
                        "after": "new", "filter": "Example"}
                       for name, before in [("selected", "old"), ("unselected", "missing")]]
            (root / "tools/critical-mutations.json").write_text(json.dumps(entries), encoding="utf-8")
            with patch.object(mutations, "__file__", str(root / "tools/run_critical_mutations.py")), \
                 patch("sys.argv", ["mutations", "--output", str(root / "evidence"), "--only", "selected"]), \
                 patch.object(mutations.subprocess, "check_output", return_value=b"source.cs\0"), \
                 patch.object(mutations.subprocess, "run") as restore, \
                 patch.object(mutations, "stop_compiler_server") as stop, \
                 patch.object(mutations, "run_tests") as run:
                with self.assertRaisesRegex(ValueError, "unselected: expected one mutation site"):
                    mutations.main()
                restore.assert_not_called()
                run.assert_not_called()
                stop.assert_called_once()

    def test_every_current_manifest_site_applies_uniquely(self):
        repo = Path(__file__).resolve().parents[2]
        entries = json.loads((repo / "tools/critical-mutations.json").read_text(encoding="utf-8-sig"))
        sources = {entry["file"]: (repo / entry["file"]).read_text(encoding="utf-8") for entry in entries}
        for entry in entries:
            with self.subTest(mutation=entry["id"]):
                changed = mutations.mutate(sources[entry["file"]], entry)
                self.assertNotEqual(sources[entry["file"]], changed)

    def test_selected_faults_cannot_claim_full_campaign_completion(self):
        entries = [{"id": "a"}, {"id": "b"}]
        selected = mutations.select_entries(entries, ["b"])
        results = [{"id": "b", "disposition": "killed"}]
        self.assertTrue(mutations.campaign_complete(selected, results))
        self.assertFalse(mutations.campaign_complete(entries, results))
        self.assertFalse(mutations.campaign_complete(entries, results + results))
        self.assertTrue(mutations.campaign_complete(entries, results + [{"id": "a", "disposition": "killed"}]))
        self.assertFalse(mutations.campaign_complete(entries, results + [{"id": "a", "disposition": "survived"}]))
        for identifiers in [[], ["missing"], ["a", "a"]]:
            with self.assertRaises(ValueError):
                mutations.select_entries(entries, identifiers)

    @staticmethod
    def trx(outcome, total=1):
        return ('<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>'
                f'<UnitTestResult outcome="{outcome}"/></Results><ResultSummary>'
                f'<Counters total="{total}" executed="1"/></ResultSummary></TestRun>')


if __name__ == "__main__":
    unittest.main()
