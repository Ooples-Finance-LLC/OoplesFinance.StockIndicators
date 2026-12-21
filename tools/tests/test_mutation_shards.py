import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from unittest.mock import patch
import merge_critical_mutations
from merge_critical_mutations import merge_shards
from run_critical_mutations import manifest_digest, select_shard, shard_matrix


def trx(outcome):
    return ('<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>'
            f'<UnitTestResult outcome="{outcome}"/></Results><ResultSummary>'
            '<Counters total="1" executed="1"/></ResultSummary></TestRun>')


class MutationShardTests(unittest.TestCase):
    def test_matrix_partitions_every_fault_once_with_bounded_shards(self):
        for size in (1, 10, 11, 352, 2560, 2561, 2717, 10000):
            entries = [{"id": str(i)} for i in range(size)]
            matrix = shard_matrix(entries)["include"]
            parts = [select_shard(entries, item["shard"], item["count"]) for item in matrix]
            self.assertLessEqual(len(matrix), 256)
            self.assertTrue(all(parts))
            self.assertLessEqual(max(map(len, parts)) - min(map(len, parts)), 1)
            if size <= 2560:
                self.assertTrue(all(len(part) <= 10 for part in parts))
            self.assertEqual(list(range(size)), sorted(int(item["id"]) for part in parts for item in part))
        with self.assertRaises(ValueError):
            shard_matrix([])
        for index, count in ((None, 2), (0, None), (-1, 1), (1, 1), (0, 0), (0, 3)):
            with self.assertRaises(ValueError):
                select_shard([{}, {}], index, count)

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.manifest = [{"id": "a"}, {"id": "b"}]
        self.directories = [self.make_shard("a"), self.make_shard("b")]

    def make_shard(self, identifier, source=b"source", selection=None):
        directory = self.root / identifier
        directory.mkdir(exist_ok=True)
        archive = directory / "source-snapshot.zip"
        with zipfile.ZipFile(archive, "w") as bundle:
            bundle.writestr("src/example.cs", source)
        digest = hashlib.sha256(source).digest()
        evidence = {"manifest": self.manifest, "selectedMutationIds": [identifier],
                    "sourceFiles": [{"path": "src/example.cs", "sha256": digest.hex()}],
                    "sourceSnapshotSha256": hashlib.sha256(b"src/example.cs\0" + digest).hexdigest(),
                    "sourceArchiveSha256": hashlib.sha256(archive.read_bytes()).hexdigest(),
                    "baseline": {"outcome": "passed", "exitCode": 0}, "baselineLibraryDigest": "baseline",
                    "selection": selection,
                    "mutations": [{"id": identifier, "disposition": "killed", "outcome": "failed", "exitCode": 1,
                                   "libraryDigest": "mutant-" + identifier}]}
        (directory / "evidence.json").write_text(json.dumps(evidence))
        for name, outcome in (("baseline", "Passed"), (identifier, "Failed")):
            (directory / name).mkdir(exist_ok=True)
            (directory / name / "results.trx").write_text(trx(outcome))
        return directory

    def change_evidence(self, edit):
        path = self.directories[0] / "evidence.json"
        data = json.loads(path.read_text())
        edit(data)
        path.write_text(json.dumps(data))

    def test_cli_merges_utf8_manifests_with_and_without_bom(self):
        for encoding in ["utf-8", "utf-8-sig"]:
            with self.subTest(encoding=encoding):
                manifest = self.root / "manifest.json"
                manifest.write_text(json.dumps(self.manifest), encoding=encoding)
                output = self.root / (encoding + "-merged.json")
                with patch("sys.argv", ["merge", "--input", str(self.root), "--output", str(output), "--manifest", str(manifest)]), patch("builtins.print"):
                    merge_critical_mutations.main()
                result = json.loads(output.read_text(encoding="utf-8"))
                self.assertTrue(result["complete"])
                self.assertEqual(self.manifest, result["manifest"])
                self.assertEqual(2, len(result["mutations"]))

    def test_complete_shards_produce_full_evidence(self):
        result = merge_shards(self.directories, self.manifest)
        self.assertTrue(result["complete"])
        self.assertEqual(2, len(result["mutations"]))

    def test_missing_or_duplicate_shards_cannot_complete(self):
        for directories in ([], self.directories[:1], self.directories + self.directories[:1]):
            with self.assertRaises(ValueError):
                merge_shards(directories, self.manifest)

    def test_baseline_metadata_cannot_override_failed_tests(self):
        (self.directories[0] / "baseline" / "results.trx").write_text(trx("Failed"))
        with self.assertRaises(ValueError):
            merge_shards(self.directories, self.manifest)

    def test_timeout_cannot_credit_partial_failure(self):
        self.change_evidence(lambda data: data["mutations"][0].update(outcome="inconclusive"))
        with self.assertRaises(ValueError):
            merge_shards(self.directories, self.manifest)

    def test_skipped_or_missing_test_evidence_is_rejected(self):
        path = self.directories[0] / "a" / "results.trx"
        path.write_text(trx("NotExecuted"))
        with self.assertRaises(ValueError):
            merge_shards(self.directories, self.manifest)
        path.unlink()
        with self.assertRaises(ValueError):
            merge_shards(self.directories, self.manifest)

    def test_different_source_snapshots_cannot_be_combined(self):
        self.make_shard("b", b"changed source")
        with self.assertRaises(ValueError):
            merge_shards(self.directories, self.manifest)

    def test_archive_tampering_is_rejected(self):
        archive = self.directories[0] / "source-snapshot.zip"
        archive.write_bytes(archive.read_bytes() + b"tampered")
        with self.assertRaises(ValueError):
            merge_shards(self.directories, self.manifest)

    def test_kill_requires_tests_against_a_rebuilt_changed_library(self):
        for digest in (None, "baseline"):
            with self.subTest(digest=digest):
                self.change_evidence(lambda data: data["mutations"][0].update(libraryDigest=digest))
                with self.assertRaises(ValueError):
                    merge_shards(self.directories, self.manifest)

    def selection(self, identifiers, mode="pull-request"):
        return {"mode": mode, "reason": "Selected by a test.", "manifestSha256": manifest_digest(self.manifest),
                "mutationIds": identifiers}

    def test_scoped_merge_checks_only_the_selected_faults_and_says_so(self):
        selection = self.selection(["b"])
        directories = [self.make_shard("b", selection=selection)]
        result = merge_shards(directories, self.manifest, selection)
        self.assertEqual("pull-request-selected-faults", result["scope"])
        self.assertFalse(result["complete"])
        self.assertTrue(result["selectedComplete"])
        self.assertIn("only the 1 of 2", result["coverage"])
        self.assertNotIn(".)", result["coverage"])
        self.assertEqual(selection, result["selection"])

    def test_scoped_merge_rejects_missing_extra_or_differently_planned_shards(self):
        selection = self.selection(["b"])
        with self.assertRaises(ValueError):
            merge_shards([], self.manifest, selection)
        with self.assertRaises(ValueError):
            merge_shards([self.make_shard("b", selection=self.selection(["a", "b"]))], self.manifest, selection)
        both = self.selection(["a", "b"])
        with self.assertRaises(ValueError):
            merge_shards([self.make_shard("b", selection=both)], self.manifest, both)
        with self.assertRaises(ValueError):
            merge_shards([self.make_shard("b", selection=selection)], self.manifest,
                         {**selection, "manifestSha256": "other"})

    def test_empty_selection_needs_no_shards_and_never_claims_completeness(self):
        result = merge_shards([], self.manifest, self.selection([]))
        self.assertEqual("no-selected-faults", result["scope"])
        self.assertFalse(result["complete"])
        with self.assertRaises(ValueError):
            merge_shards(self.directories, self.manifest, self.selection([]))

    def test_unknown_selection_mode_and_missing_baseline_identity_are_rejected(self):
        with self.assertRaises(ValueError):
            merge_shards([], self.manifest, self.selection([], mode="partial"))
        self.change_evidence(lambda data: data.pop("baselineLibraryDigest"))
        with self.assertRaises(ValueError):
            merge_shards(self.directories, self.manifest)

    def test_a_single_downloaded_shard_at_the_input_root_is_found(self):
        self.assertEqual(sorted(self.directories), merge_critical_mutations.shard_directories(self.root))
        other = tempfile.TemporaryDirectory()
        self.addCleanup(other.cleanup)
        single = Path(other.name)
        self.assertEqual([], merge_critical_mutations.shard_directories(single))
        (single / "evidence.json").write_text("{}")
        self.assertEqual([single], merge_critical_mutations.shard_directories(single))

    def test_full_selection_still_requires_the_whole_manifest(self):
        full = self.selection(["a", "b"], mode="full")
        directories = [self.make_shard("a", selection=full), self.make_shard("b", selection=full)]
        self.assertTrue(merge_shards(directories, self.manifest, full)["complete"])
        with self.assertRaises(ValueError):
            merge_shards(directories[:1], self.manifest, full)
        with self.assertRaises(ValueError):
            merge_shards(directories, self.manifest, self.selection(["b", "a"], mode="full"))

    def test_a_requested_run_is_partial_even_when_it_names_every_fault(self):
        for identifiers in (["b"], ["a", "b"]):
            with self.subTest(identifiers=identifiers):
                selection = self.selection(identifiers, mode="requested")
                result = merge_shards([self.make_shard(name, selection=selection) for name in identifiers],
                                      self.manifest, selection)
                self.assertFalse(result["complete"])
                self.assertEqual("requested-faults-partial", result["scope"])
                self.assertIn("PARTIAL", result["coverage"])
        with self.assertRaises(ValueError):
            merge_shards([], self.manifest, self.selection([], mode="requested"))

    def test_manifest_mismatch_is_rejected(self):
        self.change_evidence(lambda data: data.update(manifest=[{"id": "a"}]))
        with self.assertRaises(ValueError):
            merge_shards(self.directories, self.manifest)


if __name__ == "__main__":
    unittest.main()
