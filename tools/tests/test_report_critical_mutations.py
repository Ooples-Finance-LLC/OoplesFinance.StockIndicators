import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from report_critical_mutations import render, summarise


class ReportTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)

    def shard(self, index, mutations, selected=None, baseline="passed"):
        directory = self.root / f"critical-mutation-shard-{index}"
        directory.mkdir()
        evidence = {"baseline": {"outcome": baseline}, "mutations": mutations,
                    "selectedMutationIds": selected if selected is not None else [m["id"] for m in mutations]}
        (directory / "evidence.json").write_text(json.dumps(evidence), encoding="utf-8")

    def test_all_killed_with_a_successful_gate_is_clean(self):
        self.shard(0, [{"id": "a", "disposition": "killed"}])
        self.assertEqual(([], []), summarise(self.root, 1, "success"))

    def test_survivors_inconclusive_unrun_faults_and_broken_shards_are_reported(self):
        self.shard(0, [{"id": "a", "disposition": "survived"},
                       {"id": "b", "disposition": "inconclusive", "reason": "timeout"}], selected=["a", "b", "c"])
        self.shard(1, [], selected=["d"], baseline="failed")
        problems, faults = summarise(self.root, 3, "failure")
        self.assertEqual([("a", "survived", "tests passed"), ("b", "inconclusive", "timeout"),
                          ("c", "not run", "shard 0 stopped first")], faults)
        self.assertEqual(2, len(problems))
        self.assertIn("Shard 1", problems[0])
        self.assertIn("Shard 2 produced no evidence", problems[1])
        body = render(problems, faults, "https://example.invalid/run")
        self.assertIn("| `a` | survived |", body)
        self.assertIn("https://example.invalid/run", body)

    def test_a_lone_shard_of_several_extracted_into_the_root_keeps_its_index(self):
        evidence = {"baseline": {"outcome": "passed"}, "shardIndex": 1,
                    "mutations": [{"id": "b", "disposition": "killed"}], "selectedMutationIds": ["b"]}
        (self.root / "evidence.json").write_text(json.dumps(evidence), encoding="utf-8")
        problems, faults = summarise(self.root, 2, "failure")
        self.assertEqual([], faults)
        self.assertEqual(["Shard 0 produced no evidence."], problems)

    def test_truncated_shard_evidence_is_reported_and_the_other_shards_still_are(self):
        self.shard(0, [{"id": "a", "disposition": "killed"}])
        (self.root / "critical-mutation-shard-0" / "evidence.json").write_text('{"baseline": {"outc', encoding="utf-8")
        self.shard(1, [{"id": "b", "disposition": "survived", "reason": "tests passed"}])
        (self.root / "critical-mutation-shard-2").mkdir()
        (self.root / "critical-mutation-shard-2" / "evidence.json").write_text("[]", encoding="utf-8")
        problems, faults = summarise(self.root, 3, "failure")
        self.assertEqual(2, len(problems))
        self.assertTrue(problems[0].startswith("Shard 0 left evidence that is not valid JSON"), problems[0])
        self.assertEqual("Shard 2 left evidence that is not a JSON object.", problems[1])
        self.assertEqual([("b", "survived", "tests passed")], faults)

    def test_an_issue_body_stays_under_the_github_limit(self):
        faults = [(f"fault-{i:05d}", "inconclusive", "no complete test result " * 3) for i in range(5000)]
        body = render([], faults, "https://example.invalid/run")
        self.assertLess(len(body), 65_536)
        self.assertIn("more fault(s) not listed here", body)

    def test_a_failed_gate_is_never_reported_clean(self):
        self.shard(0, [{"id": "a", "disposition": "killed"}])
        problems, faults = summarise(self.root, 1, "cancelled")
        self.assertEqual([], faults)
        self.assertEqual(["The critical-mutations gate reported cancelled."], problems)


if __name__ == "__main__":
    unittest.main()
