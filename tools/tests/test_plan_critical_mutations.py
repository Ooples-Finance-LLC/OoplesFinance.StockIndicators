import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from plan_critical_mutations import (clause_reaches, declared_test_names, declared_test_types, filter_reaches,
                                     full_sweep_triggers, plan)
from run_critical_mutations import manifest_digest

TYPE = "Root.Tests.ValidationTests.QqeNumericalTests"


class FilterTests(unittest.TestCase):
    def test_contains_clause_reaches_a_type_through_any_part_of_its_test_names(self):
        for value in ("ValidationTests.QqeNumericalTests", "QqeNumerical", "Qqe", "QqeNumericalTests.Sell",
                      "Tests.QqeNumericalTests.EverySignal", "Root.Tests"):
            with self.subTest(value=value):
                self.assertTrue(clause_reaches(value, TYPE))
        for value in ("RmoNumericalTests", "QqeNumericalTestsExtra", "Other.QqeNumericalTests"):
            with self.subTest(value=value):
                self.assertFalse(clause_reaches(value, TYPE))

    def test_negated_clauses_never_select_and_alternatives_each_count(self):
        self.assertFalse(filter_reaches("FullyQualifiedName~RmoNumericalTests&FullyQualifiedName!~QqeNumericalTests", [TYPE]))
        self.assertTrue(filter_reaches("FullyQualifiedName~RmoNumericalTests|FullyQualifiedName~QqeNumericalTests", [TYPE]))
        self.assertTrue(filter_reaches("(FullyQualifiedName~QqeNumericalTests&FullyQualifiedName!~Enrolled)", [TYPE]))
        self.assertTrue(filter_reaches(f"FullyQualifiedName={TYPE}.Sells", [TYPE]))
        self.assertFalse(filter_reaches(f"FullyQualifiedName={TYPE}Extra.Sells", [TYPE]))

    def test_unattributable_clauses_select_conservatively(self):
        self.assertTrue(filter_reaches("Name~Sells", [TYPE]))
        self.assertTrue(filter_reaches("Category=Exact", [TYPE]))

    def test_declared_types_are_qualified_by_the_file_namespace(self):
        source = "namespace Root.Tests;\npublic sealed class Alpha { }\ninternal static class Beta { }\nrecord Gamma();"
        self.assertEqual(["Root.Tests.Alpha", "Root.Tests.Beta", "Root.Tests.Gamma"], declared_test_types(source))

    def test_nested_types_and_block_namespaces_are_named_as_the_adapter_reports_them(self):
        source = ("namespace One { class Outer { // class Fake {\n public sealed class Inner { } } }\n"
                  "namespace Two.Three { record Solo(int A); struct Pair { } }")
        self.assertEqual(["One.Outer", "One.Outer+Inner", "One.Outer.Inner",
                          "Two.Three.Pair", "Two.Three.Solo"], declared_test_types(source))

    def test_generic_and_value_task_test_methods_are_named(self):
        names = declared_test_names("namespace N;\nclass A { void Each<T>(T x) { } ValueTask<int> Later() => default; }")
        self.assertEqual(["N.A", "N.A.Each", "N.A.Later"], names)

    def test_tooling_manifest_workflow_and_library_build_changes_force_a_full_sweep(self):
        forcing = ["tools/critical-mutations.json", "tools/run_critical_mutations.py", "tools/plan_critical_mutations.py",
                   ".github/workflows/critical-correctness.yml", "tests/critical-mutations.runsettings",
                   "tests/OoplesFinance.StockIndicators.Tests.Unit.csproj", "src/OoplesFinance.StockIndicators.csproj",
                   "Directory.Build.props", "global.json", "NuGet.config", "nuget.config", "NuGet.Config", "NUGET.CONFIG"]
        ordinary = ["src/nuget.config", "src/Indicators/Qqe.cs", "tests/ValidationTests/QqeNumericalTests.cs", ".github/workflows/ci.yml",
                    "tests/ExactIntegerFrameworks/ExactIntegerFrameworks.csproj", "README.md"]
        self.assertEqual(forcing, full_sweep_triggers(forcing))
        self.assertEqual([], full_sweep_triggers(ordinary))


class PlanTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.repo = Path(self.temp.name)
        self.git("init", "-q", "-b", "master")
        self.git("config", "user.email", "test@example.invalid")
        self.git("config", "user.name", "test")
        self.entries = [
            {"id": "qqe-source", "file": "src/Qqe.cs", "filter": "FullyQualifiedName~UnrelatedTests"},
            {"id": "qqe-test", "file": "src/Shared.cs", "filter": "FullyQualifiedName~QqeNumericalTests"},
            {"id": "rmo", "file": "src/Rmo.cs", "filter": "FullyQualifiedName~RmoNumericalTests"},
        ]
        self.write("tools/critical-mutations.json", json.dumps(self.entries))
        for name in ("Qqe", "Shared", "Rmo"):
            self.write(f"src/{name}.cs", f"class {name} {{}}")
        self.write("tests/QqeNumericalTests.cs", "namespace Root.Tests;\nclass QqeNumericalTests { [Fact] void Base() { } }")
        self.commit("base")
        self.base = self.git("rev-parse", "HEAD").strip()
        self.git("checkout", "-q", "-b", "change")

    def git(self, *args):
        return subprocess.run(["git", *args], cwd=self.repo, capture_output=True, text=True, check=True).stdout

    def write(self, path, text):
        target = self.repo / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding="utf-8")

    def commit(self, message):
        self.git("add", "-A")
        self.git("commit", "-q", "-m", message)

    def ids(self, selection):
        return selection["mutationIds"]

    def test_full_scope_selects_every_fault_in_manifest_order(self):
        selection = plan(self.repo, self.entries, "full")
        self.assertEqual(["qqe-source", "qqe-test", "rmo"], self.ids(selection))
        self.assertEqual(manifest_digest(self.entries), selection["manifestSha256"])

    def test_pull_request_selects_faults_in_changed_sources_and_reached_by_changed_tests(self):
        self.write("src/Qqe.cs", "class Qqe { int x; }")
        self.write("tests/QqeNumericalTests.cs", "namespace Root.Tests;\nclass QqeNumericalTests { [Fact] void T() { } }")
        self.commit("change")
        selection = plan(self.repo, self.entries, "pull-request", self.base)
        self.assertEqual("pull-request", selection["mode"])
        self.assertEqual(["qqe-source", "qqe-test"], self.ids(selection))
        self.assertEqual(["src/Qqe.cs", "tests/QqeNumericalTests.cs"], selection["changedFiles"])

    def test_a_deleted_test_file_still_selects_the_faults_it_reached(self):
        (self.repo / "tests/QqeNumericalTests.cs").unlink()
        self.commit("delete")
        self.assertEqual(["qqe-test"], self.ids(plan(self.repo, self.entries, "pull-request", self.base)))

    def test_base_commits_after_the_branch_point_do_not_widen_the_selection(self):
        self.write("src/Rmo.cs", "class Rmo { int y; }")
        self.commit("change")
        self.git("checkout", "-q", "master")
        self.write("src/Qqe.cs", "class Qqe { int z; }")
        self.commit("master moves on")
        advanced = self.git("rev-parse", "HEAD").strip()
        self.git("checkout", "-q", "change")
        self.assertEqual(["rmo"], self.ids(plan(self.repo, self.entries, "pull-request", advanced)))

    def test_a_change_reaching_no_fault_selects_none(self):
        self.write("README.md", "docs")
        self.commit("docs")
        selection = plan(self.repo, self.entries, "pull-request", self.base)
        self.assertEqual([], self.ids(selection))

    def test_a_library_helper_with_no_fault_of_its_own_forces_the_full_sweep(self):
        self.write("src/ExactInteger.cs", "class ExactInteger { int changed; }")
        self.commit("helper")
        selection = plan(self.repo, self.entries, "pull-request", self.base)
        self.assertEqual("full", selection["mode"])
        self.assertEqual(["src/ExactInteger.cs"], selection["fullSweepTriggers"])
        self.assertEqual(["qqe-source", "qqe-test", "rmo"], self.ids(selection))

    def test_a_test_file_whose_types_another_test_file_uses_forces_the_full_sweep(self):
        self.write("tests/OrdinalFamilyNumericalTests.cs",
                   "namespace Root.Tests;\nclass OrdinalFamilyNumericalTests { [Fact] void T() { } "
                   "internal static void CheckRoutes() { } }")
        self.write("tests/QqeNumericalTests.cs",
                   "namespace Root.Tests;\nclass QqeNumericalTests { [Fact] void Base() { OrdinalFamilyNumericalTests.CheckRoutes(); } }")
        self.commit("helper user")
        middle = self.git("rev-parse", "HEAD").strip()
        self.write("tests/OrdinalFamilyNumericalTests.cs",
                   "namespace Root.Tests;\nclass OrdinalFamilyNumericalTests { [Fact] void T() { } "
                   "internal static void CheckRoutes() { int changed; } }")
        self.commit("helper change")
        selection = plan(self.repo, self.entries, "pull-request", middle)
        self.assertEqual("full", selection["mode"])
        self.assertEqual(["tests/OrdinalFamilyNumericalTests.cs"], selection["fullSweepTriggers"])

    def test_a_test_file_no_other_test_file_names_stays_scoped(self):
        self.write("tests/RmoNumericalTests.cs", "namespace Root.Tests;\nclass RmoNumericalTests { [Fact] void T() { } }")
        self.commit("rmo tests")
        selection = plan(self.repo, self.entries, "pull-request", self.base)
        self.assertEqual("pull-request", selection["mode"])
        self.assertEqual(["rmo"], self.ids(selection))

    def test_manifest_change_forces_the_full_sweep(self):
        self.write("tools/critical-mutations.json", json.dumps(self.entries, indent=1))
        self.commit("manifest")
        selection = plan(self.repo, self.entries, "pull-request", self.base)
        self.assertEqual("full", selection["mode"])
        self.assertEqual(["tools/critical-mutations.json"], selection["fullSweepTriggers"])
        self.assertEqual(["qqe-source", "qqe-test", "rmo"], self.ids(selection))

    def test_a_method_only_filter_is_reached_by_the_file_declaring_that_test(self):
        self.entries.append({"id": "pilot", "file": "src/Rmo.cs",
                             "filter": "FullyQualifiedName~ArithmeticMatchesExactBinaryInputReference"})
        self.write("tests/PilotTests.cs", "namespace Root.Tests;\nclass PilotTests {\n"
                   "  [Fact] public void ArithmeticMatchesExactBinaryInputReference() { } }")
        self.commit("pilot")
        self.assertEqual(["pilot"], self.ids(plan(self.repo, self.entries, "pull-request", self.base)))

    def test_filters_match_test_names_without_regard_to_case(self):
        self.assertTrue(filter_reaches("FullyQualifiedName~qqenumericaltests", [TYPE]))
        self.assertTrue(filter_reaches(f"FullyQualifiedName={TYPE.upper()}.Sells", [TYPE]))

    def test_shared_test_helpers_and_data_force_the_full_sweep(self):
        self.write("tests/GlobalTestData.cs", "namespace Root.Tests;\npublic class GlobalTestData { }")
        self.commit("helper")
        self.assertEqual("full", plan(self.repo, self.entries, "pull-request", self.base)["mode"])
        self.git("reset", "-q", "--hard", self.base)
        self.write("tests/Data/golden.json", "{}")
        self.commit("data")
        self.assertEqual("full", plan(self.repo, self.entries, "pull-request", self.base)["mode"])

    def test_declared_test_names_pair_methods_with_types(self):
        names = declared_test_names("namespace N;\nclass A { [Fact] public async Task Runs() { } }")
        self.assertEqual(["N.A", "N.A.Runs"], names)

    def test_pull_request_scope_requires_a_base(self):
        with self.assertRaises(ValueError):
            plan(self.repo, self.entries, "pull-request")

    def test_a_request_selects_exactly_the_named_faults_in_manifest_order_and_is_never_full(self):
        for text in ("rmo,qqe-source", "rmo qqe-source", " rmo,\n qqe-source, "):
            with self.subTest(text=text):
                selection = plan(self.repo, self.entries, "full", requested=text)
                self.assertEqual(["qqe-source", "rmo"], self.ids(selection))
                self.assertEqual("requested", selection["mode"])
        self.assertEqual("requested", plan(self.repo, self.entries, "full", requested="rmo qqe-test qqe-source")["mode"])

    def test_a_request_with_unknown_malformed_repeated_or_no_ids_is_rejected(self):
        for text, message in (("rmo nope", "Unknown.*nope"), ("rmo;$(id)", "Malformed"), ("--output=x.json", "Malformed"),
                              ("rmo rmo", "Repeated"), ("", "names no"), (" , ", "names no")):
            with self.subTest(text=text), self.assertRaisesRegex(ValueError, message):
                plan(self.repo, self.entries, "full", requested=text)


if __name__ == "__main__":
    unittest.main()
