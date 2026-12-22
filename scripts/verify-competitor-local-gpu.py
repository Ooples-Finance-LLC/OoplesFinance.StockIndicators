"""Run GPU contracts locally; require matching source and complete TRX evidence in CI."""
import getpass
import gzip
import hashlib
import importlib.util
import json
from pathlib import Path
import os
import platform
import re
import shutil
import socket
import subprocess
import sys
import tempfile
from urllib.parse import quote
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[1]
EVIDENCE = ROOT / "benchmarks/results/shared-rollout/local-gpu-contracts"
# Evidence lives in a directory named for the source fingerprint it was recorded on. Branches that record on different
# sources write different paths, so merging them never conflicts textually; the merged source has a fingerprint of its
# own and no directory yet, so `verify` still refuses it until it is re-recorded. A recording removes every other
# directory: they are immutable once written, so that deletion also merges cleanly.
KEY_LENGTH = 16


def evidence_dir(fingerprint):
    return EVIDENCE / fingerprint[:KEY_LENGTH]


def is_recording_dir(path):
    return path.is_dir() and len(path.name) == KEY_LENGTH and all(c in "0123456789abcdef" for c in path.name)


FLAT_FILES = ("receipt.json", "gpu.trx.gz")


def other_recordings(fingerprint):
    """Every recording that is not this source's: other keyed directories and the pre-keyed flat files."""
    if not EVIDENCE.exists():
        return []
    target = evidence_dir(fingerprint)
    return sorted(path for path in EVIDENCE.iterdir()
                  if (is_recording_dir(path) and path != target) or (path.is_file() and path.name in FLAT_FILES))


def private_names():
    """The account and machine names of whoever records, with their replacements. Read at run time, never stored."""
    names = {}
    for name in (os.environ.get("COMPUTERNAME"), socket.gethostname(), platform.node()):
        names[name] = "machine"
    for name in (os.environ.get("USERNAME"), os.environ.get("USER"), getpass.getuser(), Path.home().name):
        names[name] = "user"
    names = {name: neutral for name, neutral in names.items() if name}
    if set(names.values()) != {"machine", "user"}:
        raise ValueError("Cannot tell which account and machine names to keep out of the recording")
    return names


def spellings(name):
    """The name as plain text, and as XML, JSON and a URI write it."""
    return {name, escape(name, {'"': "&quot;", "'": "&apos;"}), json.dumps(name)[1:-1], quote(name)}


def remove_names(text, names):
    # Longest first, so a name that contains another is replaced whole.
    replacements = sorted(((spelling, neutral) for name, neutral in names.items() for spelling in spellings(name)),
                          key=lambda item: -len(item[0]))
    for spelling, neutral in replacements:
        text = re.sub(re.escape(spelling), neutral, text, flags=re.IGNORECASE)
    return text


def require_no_names(names, **evidence):
    """Refuses evidence that still holds a name in any spelling or case, without printing the name."""
    for part, text in evidence.items():
        for name, neutral in names.items():
            if any(spelling.lower() in text.lower() for spelling in spellings(name)):
                raise ValueError(f"The {part} still contains the {neutral} name; nothing was recorded")


def receipt_text(receipt):
    return json.dumps(receipt, indent=2) + "\n"


def neutral_recording(receipt, trx, names):
    """The receipt and TRX without the recorder's names. The hash is taken last, so it covers the published TRX."""
    trx = remove_names(trx.decode("utf-8"), names).encode("utf-8")
    receipt = json.loads(remove_names(receipt_text(receipt), names))
    receipt["trx_sha256"] = hashlib.sha256(trx).hexdigest()
    require_no_names(names, receipt=receipt_text(receipt), trx=trx.decode("utf-8"))
    return receipt, trx


def write_recording(fingerprint, receipt, trx):
    """Writes this source's recording, then removes every other one, so a failed write never leaves none."""
    target = evidence_dir(fingerprint)
    target.mkdir(parents=True, exist_ok=True)
    (target / "gpu.trx.gz").write_bytes(gzip.compress(trx, mtime=0))
    (target / "receipt.json").write_text(receipt_text(receipt), encoding="utf-8")
    for stale in other_recordings(fingerprint):
        if stale.is_dir():
            shutil.rmtree(stale)
        else:
            stale.unlink()   # the pre-keyed flat layout; the README stays
METHODS = ROOT / "scripts/competitor-gpu-methods.json"
PROJECT = "benchmarks/OoplesFinance.StockIndicators.CompetitorTests"
RELEASE_VERSION = b"x-release-please-version"
spec = importlib.util.spec_from_file_location("contracts", ROOT / "scripts/run-competitor-contracts.py")
contracts = importlib.util.module_from_spec(spec)
spec.loader.exec_module(contracts)


def source_fingerprint(root):
    paths = ["src", "benchmarks/OoplesFinance.StockIndicators.CompetitorBenchmarks", PROJECT,
             "scripts/run-competitor-contracts.py", "scripts/verify-competitor-local-gpu.py",
             "scripts/competitor-gpu-methods.json", "Directory.Build.props", "Directory.Build.targets",
             "Directory.Packages.props", "global.json", "NuGet.Config", "nuget.config"]
    listed = subprocess.check_output(["git", "ls-files", "--cached", "--others", "--exclude-standard",
                                      "-z", "--", *paths], cwd=root).decode().split("\0")
    digest = hashlib.sha256()
    for name in sorted(set(filter(None, listed))):
        # Source files are text; Git's platform line-ending conversion is immaterial.
        content = (root / name).read_bytes().replace(b"\r\n", b"\n")
        # A release only rewrites the lines it marks as its version, which no contract reads.
        content = b"\n".join(line for line in content.split(b"\n") if RELEASE_VERSION not in line)
        digest.update(name.encode() + b"\0" + hashlib.sha256(content).digest())
    return digest.hexdigest()


def load_recording(fingerprint):
    folder = evidence_dir(fingerprint)
    if not (folder / "receipt.json").is_file() or not (folder / "gpu.trx.gz").is_file():
        raise ValueError("Local GPU evidence is stale for this source or method inventory: no recording for source "
                         f"{fingerprint[:KEY_LENGTH]}; run `record` on this source")
    extra = other_recordings(fingerprint)
    if extra:
        # The hosted timing pipeline reads the single recording of a commit; a leftover one would be read instead.
        raise ValueError("Local GPU evidence holds recordings for other sources: "
                         + ", ".join(path.name for path in extra) + "; run `record` on this source")
    return (json.loads((folder / "receipt.json").read_text(encoding="utf-8")),
            gzip.decompress((folder / "gpu.trx.gz").read_bytes()))


def partition(methods, gpu):
    if not gpu or gpu != sorted(set(gpu)) or methods != sorted(set(methods)):
        raise ValueError("Contract inventories must be nonempty, sorted and unique")
    if not set(gpu) < set(methods):
        raise ValueError("GPU inventory must be a strict subset of discovered contracts")
    return [name for name in methods if name not in set(gpu)]


def verify_evidence(receipt, trx, gpu, fingerprint):
    if receipt["source_sha256"] != fingerprint or receipt["methods"] != gpu:
        raise ValueError("Local GPU evidence is stale for this source or method inventory")
    if hashlib.sha256(trx).hexdigest() != receipt["trx_sha256"]:
        raise ValueError("Local GPU TRX hash mismatch")
    with tempfile.TemporaryDirectory() as folder:
        path = Path(folder) / "gpu.trx"
        path.write_bytes(trx)
        count = contracts.verify_trx(path, gpu)
    if count != receipt["passed_cases"] or count < len(gpu):
        raise ValueError("Local GPU case count does not match verified results")
    return count


def record(device):
    gpu = json.loads(METHODS.read_text())
    before = source_fingerprint(ROOT)
    subprocess.run(["dotnet", "build", PROJECT, "-c", "Release", "--no-restore",
                    "-p:GeneratePackageOnBuild=false"], cwd=ROOT, check=True)
    dll = ROOT / PROJECT / "bin/Release/net10.0/OoplesFinance.StockIndicators.CompetitorTests.dll"
    with tempfile.TemporaryDirectory(prefix="si-gpu-contracts-") as folder:
        directory = Path(folder)
        settings = directory / "serial.runsettings"
        settings.write_text('<RunSettings><RunConfiguration><MaxCpuCount>1</MaxCpuCount></RunConfiguration>'
                            '<xUnit><ParallelizeTestCollections>false</ParallelizeTestCollections>'
                            '<MaxParallelThreads>1</MaxParallelThreads></xUnit></RunSettings>')
        subprocess.run(["dotnet", "vstest", str(dll), "/Settings:" + str(settings),
                        "/TestCaseFilter:" + "|".join("FullyQualifiedName=" + name for name in gpu),
                        "/Logger:trx;LogFileName=gpu.trx", "/ResultsDirectory:" + str(directory)],
                       cwd=ROOT, check=True)
        trx = (directory / "gpu.trx").read_bytes()
        count = contracts.verify_trx(directory / "gpu.trx", gpu)
    if source_fingerprint(ROOT) != before:
        raise ValueError("Sources changed during local GPU validation")
    receipt = {"source_sha256": before, "methods": gpu, "passed_cases": count, "trx_sha256": None, "host": platform.platform(),
               "device": device, "dotnet_info": subprocess.check_output(["dotnet", "--info"]).decode(),
               "test_assembly_sha256": hashlib.sha256(dll.read_bytes()).hexdigest(),
               "note": "Actual RequiredGPU fixture execution; correctness evidence, not performance qualification."}
    receipt, trx = neutral_recording(receipt, trx, private_names())
    verify_evidence(receipt, trx, gpu, before)
    write_recording(before, receipt, trx)
    print(f"Recorded {count} passing local GPU cases across {len(gpu)} methods")


def main(args):
    if len(args) == 2 and args[0] == "record":
        record(args[1])
    elif len(args) == 3 and args[0] == "verify":
        methods = json.loads(Path(args[1]).read_text())
        gpu = json.loads(METHODS.read_text())
        cpu = partition(methods, gpu)
        fingerprint = source_fingerprint(ROOT)
        receipt, trx = load_recording(fingerprint)
        count = verify_evidence(receipt, trx, gpu, fingerprint)
        Path(args[2]).write_text(json.dumps(cpu, indent=2) + "\n", encoding="utf-8")
        print(f"Verified {count} local GPU cases; {len(cpu)} methods remain assigned to hosted CI")
    else:
        raise ValueError("Usage: record DEVICE_DESCRIPTION | verify ALL_METHODS CPU_METHODS")


if __name__ == "__main__":
    main(sys.argv[1:])
