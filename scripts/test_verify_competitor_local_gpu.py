import copy
import hashlib
import importlib.util
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest import mock

spec = importlib.util.spec_from_file_location("gpu", Path(__file__).with_name("verify-competitor-local-gpu.py"))
gpu = importlib.util.module_from_spec(spec)
spec.loader.exec_module(gpu)


class LocalGpuEvidenceTests(unittest.TestCase):
    def test_partition_is_complete_and_rejects_missing_or_duplicated_gpu_methods(self):
        self.assertEqual(["A.Cpu", "C.Cpu"], gpu.partition(["A.Cpu", "B.Gpu", "C.Cpu"], ["B.Gpu"]))
        for methods in [[], ["B.Gpu", "B.Gpu"], ["Missing.Gpu"], ["A.Cpu", "B.Gpu", "C.Cpu"]]:
            with self.assertRaises(ValueError):
                gpu.partition(["A.Cpu", "B.Gpu", "C.Cpu"], methods)

    def test_receipt_requires_current_sources_and_all_passing_trx_cases(self):
        xml = b'''<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <TestDefinitions><UnitTest id="1"><TestMethod className="A" name="Gpu"/></UnitTest></TestDefinitions>
          <Results><UnitTestResult testId="1" testName="A.Gpu(1)" outcome="Passed"/>
          <UnitTestResult testId="1" testName="A.Gpu(2)" outcome="Passed"/></Results></TestRun>'''
        receipt = {"source_sha256": "current", "methods": ["A.Gpu"], "passed_cases": 2,
                   "trx_sha256": hashlib.sha256(xml).hexdigest()}
        self.assertEqual(2, gpu.verify_evidence(receipt, xml, ["A.Gpu"], "current"))
        for key, value in [("source_sha256", "stale"), ("methods", []), ("passed_cases", 1), ("trx_sha256", "wrong")]:
            changed = copy.deepcopy(receipt)
            changed[key] = value
            with self.assertRaises(ValueError):
                gpu.verify_evidence(changed, xml, ["A.Gpu"], "current")
        for outcome in [b"Failed", b"NotExecuted"]:
            changed_xml = xml.replace(b'outcome="Passed"', b'outcome="' + outcome + b'"', 1)
            changed = dict(receipt, trx_sha256=hashlib.sha256(changed_xml).hexdigest())
            with self.assertRaises(ValueError):
                gpu.verify_evidence(changed, changed_xml, ["A.Gpu"], "current")
        with self.assertRaises(ValueError):
            gpu.verify_evidence(dict(receipt, methods=["A.Gpu", "B.Gpu"]), xml, ["A.Gpu", "B.Gpu"], "current")

    NAMES = {"Zorblax": "user", "QUUX-RIG": "machine", "quux-rig.example": "machine", "Zoë & Co": "user"}
    NAMED_TRX = """\ufeff<TestRun name="Zorblax@QUUX-RIG 2026-01-01" runUser="QUUX-RIG\\Zorblax"
          xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <TestSettings><Deployment runDeploymentRoot="zorblax_QUUX-RIG_2026"/></TestSettings>
          <TestDefinitions><UnitTest id="1" storage="c:\\users\\zorblax\\a.dll">
          <TestMethod codeBase="C:\\Users\\ZORBLAX\\a.dll" className="A" name="Gpu"/></UnitTest></TestDefinitions>
          <Results><UnitTestResult testId="1" testName="A.Gpu(1)" computerName="quux-rig.example" outcome="Passed">
          <Output><StdOut>at /home/Zorblax on Quux-Rig for Zoë &amp; Co, file:///Zo%C3%AB%20%26%20Co</StdOut></Output>
          </UnitTestResult></Results></TestRun>""".encode("utf-8")

    def test_recording_replaces_every_name_and_its_hash_covers_the_published_trx(self):
        receipt = {"source_sha256": "current", "methods": ["A.Gpu"], "passed_cases": 1, "trx_sha256": None,
                   "host": "Windows on quux-rig", "device": "Card of Zoë & Co", "dotnet_info": "C:\\Users\\zorblax\\sdk"}
        clean, trx = gpu.neutral_recording(receipt, self.NAMED_TRX, self.NAMES)
        published = (gpu.receipt_text(clean) + trx.decode("utf-8")).lower()
        for name in ["zorblax", "quux", "zoë", "zo\\u00eb", "zo%c3%ab"]:
            self.assertNotIn(name, published)
        self.assertIn(b'runUser="machine\\user"', trx)
        self.assertIn(b'computerName="machine"', trx)
        self.assertEqual("C:\\Users\\user\\sdk", clean["dotnet_info"])
        self.assertEqual(hashlib.sha256(trx).hexdigest(), clean["trx_sha256"])
        self.assertEqual(1, gpu.verify_evidence(clean, trx, ["A.Gpu"], "current"))

    def test_a_name_left_in_either_file_refuses_the_recording_without_printing_it(self):
        for evidence in [{"receipt": "ran on qUUx-Rig", "trx": ""}, {"receipt": "", "trx": "C:/Users/ZORBLAX/a"}]:
            with self.assertRaisesRegex(ValueError, "still contains") as caught:
                gpu.require_no_names(self.NAMES, **evidence)
            self.assertNotRegex(str(caught.exception).lower(), "zorblax|quux")
        with self.assertRaisesRegex(ValueError, "trx still contains"):
            gpu.neutral_recording({}, b"a user", {"user": "user"})

    def test_names_come_from_the_environment_and_must_be_known(self):
        env = {"USERNAME": "Zorblax", "COMPUTERNAME": "QUUX-RIG"}
        with mock.patch.dict(gpu.os.environ, env):
            names = gpu.private_names()
        self.assertEqual(("user", "machine"), (names["Zorblax"], names["QUUX-RIG"]))
        with mock.patch.dict(gpu.os.environ, {"COMPUTERNAME": ""}), \
                mock.patch.object(gpu.socket, "gethostname", return_value=""), \
                mock.patch.object(gpu.platform, "node", return_value=""), self.assertRaises(ValueError):
            gpu.private_names()

    def test_fingerprint_tracks_new_sources_and_resources_but_normalizes_line_endings(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            subprocess.run(["git", "init", "-q", str(root)], check=True)
            (root / "src").mkdir()
            source = root / "src/Indicator.cs"
            source.write_bytes(b"first\nsecond\n")
            before = gpu.source_fingerprint(root)
            source.write_bytes(b"first\r\nsecond\r\n")
            self.assertEqual(before, gpu.source_fingerprint(root))
            source.write_bytes(b"changed\n")
            changed = gpu.source_fingerprint(root)
            self.assertNotEqual(before, changed)
            (root / "src/reference.txt").write_text("new embedded reference")
            self.assertNotEqual(changed, gpu.source_fingerprint(root))

    def test_fingerprint_ignores_only_the_marked_release_version(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            subprocess.run(["git", "init", "-q", str(root)], check=True)
            (root / "src").mkdir()
            project = root / "src/Library.csproj"
            text = ("<Version>1.1.0</Version> <!-- x-release-please-version -->\n"
                    '<PackageReference Include="Dependency" Version="1.0.0" />\n')
            project.write_text(text)
            before = gpu.source_fingerprint(root)
            project.write_text(text.replace("1.1.0", "2.0.0"))
            self.assertEqual(before, gpu.source_fingerprint(root))
            project.write_text(text.replace('Version="1.0.0"', 'Version="1.0.1"'))
            self.assertNotEqual(before, gpu.source_fingerprint(root))


    def test_evidence_directory_is_keyed_by_the_source_fingerprint(self):
        # Two sources record into different paths, so two branches' recordings never edit the same file.
        first, second = "a" * 64, "b" * 64
        self.assertNotEqual(gpu.evidence_dir(first), gpu.evidence_dir(second))
        self.assertEqual(gpu.EVIDENCE / first[:gpu.KEY_LENGTH], gpu.evidence_dir(first))

    def evidence_in(self, folder):
        original = gpu.EVIDENCE
        gpu.EVIDENCE = Path(folder)
        self.addCleanup(setattr, gpu, "EVIDENCE", original)
        return Path(folder)

    def test_verify_refuses_a_source_with_no_recording(self):
        # A merged source has a fingerprint of its own: with only its parents' recordings present it must be stale.
        with tempfile.TemporaryDirectory() as folder:
            evidence = self.evidence_in(folder)
            gpu.write_recording("c" * 64, {"device": "GPU \u00e9"}, b"<TestRun/>")
            with self.assertRaisesRegex(ValueError, "stale"):
                gpu.load_recording("d" * 64)
            self.assertEqual(({"device": "GPU \u00e9"}, b"<TestRun/>"), gpu.load_recording("c" * 64))
            self.assertTrue((evidence / ("c" * gpu.KEY_LENGTH) / "receipt.json").is_file())

    def test_a_recording_with_only_one_of_its_files_is_refused(self):
        for present in ("receipt.json", "gpu.trx.gz"):
            with tempfile.TemporaryDirectory() as folder:
                evidence = self.evidence_in(folder)
                gpu.write_recording("c" * 64, {}, b"x")
                missing = {"receipt.json", "gpu.trx.gz"} - {present}
                (evidence / ("c" * gpu.KEY_LENGTH) / missing.pop()).unlink()
                with self.assertRaisesRegex(ValueError, "stale"):
                    gpu.load_recording("c" * 64)

    def test_recording_replaces_every_other_recording_and_keeps_other_files(self):
        with tempfile.TemporaryDirectory() as folder:
            evidence = self.evidence_in(folder)
            (evidence / "README.md").write_text("kept")
            (evidence / "receipt.json").write_text("{}")
            (evidence / "gpu.trx.gz").write_bytes(b"")
            (evidence / ("a" * gpu.KEY_LENGTH)).mkdir()
            (evidence / ("a" * gpu.KEY_LENGTH) / "receipt.json").write_text("{}")
            (evidence / "notes").mkdir()
            gpu.write_recording("b" * 64, {"k": 1}, b"trx")
            self.assertEqual(["README.md", "b" * gpu.KEY_LENGTH, "notes"],
                             sorted(path.name for path in evidence.iterdir()))
            self.assertEqual(({"k": 1}, b"trx"), gpu.load_recording("b" * 64))

    def test_verify_refuses_a_recording_left_beside_another_source(self):
        # The hosted pipeline reads the one recording of a commit, so a leftover must not pass verification.
        for leftover in ("dir", "flat"):
            with tempfile.TemporaryDirectory() as folder:
                evidence = self.evidence_in(folder)
                gpu.write_recording("b" * 64, {}, b"trx")
                if leftover == "dir":
                    (evidence / ("a" * gpu.KEY_LENGTH)).mkdir()
                else:
                    (evidence / "receipt.json").write_text("{}")
                with self.assertRaisesRegex(ValueError, "other sources"):
                    gpu.load_recording("b" * 64)

if __name__ == "__main__":
    unittest.main()
