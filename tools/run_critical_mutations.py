"""Execute reviewed critical faults in an isolated source snapshot; never edit the working tree."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import signal
import sys
import subprocess
import tempfile
import time
import xml.etree.ElementTree as ET
import zipfile

TRX = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}  # NOSONAR(S5332) XML namespace identifier, never a network request.


def test_outcome(path):
    """Missing, empty, skipped, or malformed test evidence never counts as a mutation kill."""
    if not path.exists():
        return "inconclusive"
    try:
        root = ET.parse(path)
        results = root.findall(".//t:UnitTestResult", TRX)
        if not results or any(r.get("outcome") not in ("Passed", "Failed") for r in results):
            return "inconclusive"
        counters = root.find(".//t:ResultSummary/t:Counters", TRX)
        if counters is None or int(counters.get("executed", "-1")) != len(results) or int(counters.get("total", "-1")) != len(results):
            return "inconclusive"
        return "failed" if any(r.get("outcome") == "Failed" for r in results) else "passed"
    except (ET.ParseError, OSError, ValueError):
        return "inconclusive"


def mutate(source, entry):
    start = source.index(entry["scope"]) if entry.get("scope") else 0
    end = len(source)
    if entry.get("scope"):
        line_start = source.rfind("\n", 0, start) + 1
        indent = source[line_start:start]
        if indent.strip():
            raise ValueError("Scope must begin at a declaration, after indentation only.")
        end = source.index("\n" + indent + "}", start) + len(indent) + 2
    region = source[start:end]
    matches = region.count(entry["before"])
    if matches != 1:
        raise ValueError(f"{entry['id']}: expected one mutation site, found {matches}")
    return source[:start] + region.replace(entry["before"], entry["after"], 1) + source[end:]


def stop_process_tree(process, log):
    """A timed-out dotnet parent must not leave a testhost holding the isolated snapshot open."""
    if os.name == "nt":
        subprocess.run(["taskkill", "/PID", str(process.pid), "/T", "/F"],
                       stdout=log, stderr=subprocess.STDOUT, check=False, timeout=30)
    else:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
    process.wait(timeout=30)


TEST_PROJECT = "tests/OoplesFinance.StockIndicators.Tests.Unit.csproj"
LIBRARY_PROJECT = "src/OoplesFinance.StockIndicators.csproj"
LIBRARY_OUTPUT = "src/bin/Release/net10.0"
TEST_OUTPUT = "tests/bin/Release/net10.0"
# The files a library build replaces in the test output; the test assembly itself never changes.
LIBRARY_FILES = ("OoplesFinance.StockIndicators.dll", "OoplesFinance.StockIndicators.pdb")
BUILD_PROPERTIES = ["-c", "Release", "-f", "net10.0", "-p:TargetFrameworks=net10.0", "-p:GeneratePackageOnBuild=false",
                    "--no-restore"]
DOTNET_ENV = {"MSBUILDDISABLENODEREUSE": "1", "DOTNET_CLI_USE_MSBUILD_SERVER": "0"}


def run_logged(args, worktree, log_path, timeout):
    """Run one dotnet step into its own log. Returns the exit code, or None after a timeout."""
    with log_path.open("w", encoding="utf-8") as log:
        process = subprocess.Popen(args, cwd=worktree, env=dict(os.environ, **DOTNET_ENV), stdout=log,
                                   stderr=subprocess.STDOUT, start_new_session=os.name != "nt")
        try:
            return process.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            stop_process_tree(process, log)
            return None


def compiler_server(worktree):
    """Builds share one compiler server per shard, so the compiler stays warm from one fault to the next.

    A cold compile of the library takes about twice as long as a warm one, and the output is
    identical. The server is named after the shard's workspace so concurrent shards never share it.
    """
    return ["-p:UseSharedCompilation=true", f"-p:SharedCompilationId={worktree.name}"]


def stop_compiler_server(worktree):
    """Stop this shard's compiler server. On Windows it holds the workspace's generator open.

    A server that will not stop is reported, not raised: the caller still has to clean up.
    """
    try:
        _shutdown_compiler_server(worktree)
    except (OSError, subprocess.TimeoutExpired) as error:
        print(f"warning: could not stop the compiler server for {worktree.name}: {error}", file=sys.stderr, flush=True)


def _shutdown_compiler_server(worktree):
    version = subprocess.run(["dotnet", "--version"], cwd=worktree, capture_output=True, text=True, check=False).stdout.strip()
    sdks = subprocess.run(["dotnet", "--list-sdks"], cwd=worktree, capture_output=True, text=True, check=False).stdout
    for line in sdks.splitlines():
        if line.startswith(version + " ["):
            server = Path(line.split("[", 1)[1].rstrip("]")) / version / "Roslyn/bincore/VBCSCompiler.dll"
            subprocess.run(["dotnet", str(server), "-shutdown", f"-pipename:{worktree.name}"],
                           capture_output=True, check=False, timeout=120)
            return


def build_tests(worktree, log_path, timeout):
    """Compile the test project and everything it references once, before any test runs."""
    return run_logged(["dotnet", "build", TEST_PROJECT, *BUILD_PROPERTIES, *compiler_server(worktree)],
                      worktree, log_path, timeout)


GENERATOR_PREFIX = "src/SourceGeneration/"
GENERATOR_PROJECT = "src/SourceGeneration/OoplesFinance.StockIndicators.SourceGeneration.csproj"


def mutates_generator(entry):
    """A fault in the source generator only reaches the library when the generator itself is rebuilt."""
    return entry.get("file", "").startswith(GENERATOR_PREFIX)


def build_library(worktree, log_path, timeout, generator=False):
    """Recompile only the mutated library. Its references and generator were built with the tests.

    A generator fault rebuilds the generator too, without the shared compiler server, which would
    otherwise keep serving the analyzer it already loaded.
    """
    if generator:
        args = ["dotnet", "build", LIBRARY_PROJECT, *BUILD_PROPERTIES, "-p:UseSharedCompilation=false"]
    else:
        args = ["dotnet", "build", LIBRARY_PROJECT, *BUILD_PROPERTIES, *compiler_server(worktree), "--no-dependencies"]
    return run_logged(args, worktree, log_path, timeout)


def rebuild_generator(worktree, log_path, timeout):
    """Put the unmutated generator back after a generator fault, so later builds load the original."""
    return run_logged(["dotnet", "build", GENERATOR_PROJECT, "-c", "Release", "--no-restore",
                       "-p:UseSharedCompilation=false"], worktree, log_path, timeout)


def library_digest(directory):
    # The assembly alone: a fault must change compiled code, and a changed PDB by itself is not a mutant.
    return hashlib.sha256((directory / LIBRARY_FILES[0]).read_bytes()).hexdigest()


# A test host can hold the library for a moment after dotnet test returns; Windows then refuses to overwrite it
# (WinError 32). The copy waits that out instead of failing the shard.
INSTALL_ATTEMPTS = 20
INSTALL_DELAY_SECONDS = 1.5


def copy_when_released(source, target, attempts=INSTALL_ATTEMPTS, delay=INSTALL_DELAY_SECONDS):
    for attempt in range(attempts):
        try:
            shutil.copy2(source, target)
            return
        except PermissionError:
            if attempt == attempts - 1:
                raise
            time.sleep(delay)


def install_library(worktree, source):
    """Copy a built library over the one the test project loads, and return its digest."""
    target = worktree / TEST_OUTPUT
    for name in LIBRARY_FILES:
        copy_when_released(source / name, target / name)
    return library_digest(target)


def run_tests(worktree, directory, test_filter, timeout):
    """Run already-built tests against whatever library is installed in the test output."""
    directory.mkdir(parents=True, exist_ok=True)
    args = ["dotnet", "test", TEST_PROJECT, *BUILD_PROPERTIES, "--no-build", "--disable-build-servers", "--filter", test_filter,
            "--settings", "tests/critical-mutations.runsettings",
            "--logger", "trx;LogFileName=results.trx", "--results-directory", str(directory), "--verbosity", "quiet"]
    started = time.monotonic()
    exit_code = run_logged(args, worktree, directory / "run.log", timeout)
    if exit_code is None:
        return {"outcome": "inconclusive", "reason": "timeout", "seconds": time.monotonic() - started}
    outcome = test_outcome(directory / "results.trx")
    if exit_code not in (0, 1) or (exit_code == 0) != (outcome == "passed"):
        outcome = "inconclusive"
    return {"outcome": outcome, "exitCode": exit_code, "seconds": time.monotonic() - started}


def run_mutant(worktree, directory, entry, baseline, timeout):
    """Build the mutated library alone, test it with --no-build, then reinstall the baseline library.

    A mutant counts only when its build succeeds and yields a library that differs from the
    baseline, so a stale or unchanged binary can never be credited with a kill.
    """
    directory.mkdir(parents=True, exist_ok=True)
    started = time.monotonic()
    try:
        # Remove the last build's output first, so a build that compiles nothing cannot leave a previous
        # mutant in place to be credited with this fault's kill.
        for name in LIBRARY_FILES:
            (worktree / LIBRARY_OUTPUT / name).unlink(missing_ok=True)
        built = build_library(worktree, directory / "build.log", timeout, mutates_generator(entry))
        build_seconds = time.monotonic() - started
        if built != 0:
            return {"outcome": "inconclusive", "reason": "timeout" if built is None else "build-failed",
                    "buildSeconds": build_seconds, "seconds": build_seconds}
        # A build that wrote no library compiled nothing new: there is no mutant to credit.
        if not all((worktree / LIBRARY_OUTPUT / name).exists() for name in LIBRARY_FILES):
            return {"outcome": "inconclusive", "reason": "library-unchanged", "buildSeconds": build_seconds,
                    "seconds": time.monotonic() - started}
        digest = install_library(worktree, worktree / LIBRARY_OUTPUT)
        if digest == baseline:
            return {"outcome": "inconclusive", "reason": "library-unchanged", "buildSeconds": build_seconds,
                    "seconds": time.monotonic() - started}
        result = run_tests(worktree, directory, entry["filter"], max(1, timeout - int(build_seconds)))
        return {**result, "libraryDigest": digest, "buildSeconds": build_seconds,
                "testSeconds": result["seconds"], "seconds": time.monotonic() - started}
    finally:
        if install_library(worktree, worktree / "baseline-library") != baseline:
            raise RuntimeError("Could not reinstall the baseline library into the test output.")


def select_entries(entries, identifiers):
    if identifiers is None:
        return entries
    if not identifiers or len(set(identifiers)) != len(identifiers):
        raise ValueError("Select distinct nonempty mutation IDs.")
    if set(identifiers) - {entry["id"] for entry in entries}:
        raise ValueError("Unknown mutation ID.")
    return [entry for entry in entries if entry["id"] in identifiers]


def campaign_complete(entries, results):
    return (len(results) == len(entries) and
            {result["id"] for result in results} == {entry["id"] for entry in entries} and
            all(result["disposition"] == "killed" for result in results))


def select_shard(entries, index, count):
    if index is None and count is None:
        return entries
    if index is None or count is None or not 1 <= count <= len(entries) or not 0 <= index < count:
        raise ValueError("Supply a valid zero-based shard index and a count no larger than the manifest.")
    return entries[index::count]


def shard_matrix(entries):
    # Target ten faults per shard, then grow shards rather than dropping faults
    # or exceeding GitHub's 256-job matrix limit as the catalog grows.
    count = min(256, (len(entries) + 9) // 10)
    if count == 0:
        raise ValueError("The mutation manifest must be nonempty.")
    return {"include": [{"shard": index, "count": count} for index in range(count)]}


def load_manifest(repo):
    entries = json.loads((repo / "tools/critical-mutations.json").read_text(encoding="utf-8-sig"))
    if not entries or len({m["id"] for m in entries}) != len(entries):
        raise ValueError("Critical faults must be nonempty and uniquely named.")
    return entries


def manifest_digest(entries):
    return hashlib.sha256(json.dumps(entries, sort_keys=True).encode("utf-8")).hexdigest()


def load_selection(path, entries):
    """A planned selection must name distinct faults from this exact manifest."""
    selection = json.loads(Path(path).read_text(encoding="utf-8"))
    if selection.get("manifestSha256") != manifest_digest(entries):
        raise ValueError("The selection was planned against a different manifest.")
    identifiers = selection.get("mutationIds")
    if not isinstance(identifiers, list) or not identifiers:
        raise ValueError("A selection with no faults has nothing to run.")
    if selection.get("mode") == "full" and identifiers != [entry["id"] for entry in entries]:
        raise ValueError("A full selection must name every manifest fault in manifest order.")
    return selection, select_entries(entries, identifiers)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", default="artifacts/correctness/mutations")
    parser.add_argument("--timeout", type=int, default=300)
    parser.add_argument("--baseline-timeout", type=int, default=1800,
                        help="Seconds for the one test build, and again for the union of all selected test filters.")
    parser.add_argument("--only", nargs="+", help="Run selected faults; a subset cannot satisfy the full release gate.")
    parser.add_argument("--selection", help="A plan_critical_mutations.py record; shards then partition its faults.")
    parser.add_argument("--shard-index", type=int)
    parser.add_argument("--shard-count", type=int)
    parser.add_argument("--list-shards", action="store_true", help="Print the complete CI matrix without executing tests.")
    args = parser.parse_args()
    if args.timeout <= 0 or args.baseline_timeout <= 0:
        raise ValueError("The per-run timeout must be positive.")
    repo = Path(__file__).resolve().parent.parent
    all_entries = load_manifest(repo)
    if args.list_shards:
        print(json.dumps(shard_matrix(all_entries)))
        return 0
    if args.only is not None and (args.selection is not None or args.shard_index is not None or args.shard_count is not None):
        raise ValueError("Do not combine a selected subset with a planned selection or CI sharding.")
    selection = None
    if args.selection is not None:
        selection, chosen = load_selection(args.selection, all_entries)
    else:
        chosen = select_entries(all_entries, args.only)
    entries = select_shard(chosen, args.shard_index, args.shard_count)
    output = Path(args.output).resolve()
    if output.exists() and any(output.iterdir()):
        raise ValueError("Use a new output directory so stale test results cannot satisfy the gate.")
    output.mkdir(parents=True, exist_ok=True)
    paths = sorted(set(p for p in subprocess.check_output(
        ["git", "ls-files", "-c", "-o", "--exclude-standard", "-z"], cwd=repo).decode("utf-8").split("\0") if p))
    temp_root = Path(tempfile.gettempdir()).resolve()
    worktree = Path(tempfile.mkdtemp(prefix="si-critical-", dir=temp_root)).resolve()
    requested = selection is not None and selection.get("mode") == "requested"
    full = len(chosen) == len(all_entries) and not requested
    evidence = {"scope": "reviewed-critical-faults" if full else "selected-critical-faults",
                "requiredKillRate": 1.0, "manifest": all_entries, "selection": selection,
                "selectedMutationIds": [entry["id"] for entry in entries], "sourceFiles": [], "mutations": [],
                "shardIndex": args.shard_index if args.shard_index is not None else 0}
    try:
        snapshot = hashlib.sha256()
        for relative in paths:
            source = (repo / relative).resolve()
            target = (worktree / relative).resolve()
            if not source.is_relative_to(repo) or not target.is_relative_to(worktree):
                raise ValueError("Snapshot path escapes the source or isolated workspace.")
            if not source.is_file():
                continue
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, target)
            digest = hashlib.sha256(target.read_bytes()).digest()
            snapshot.update(relative.encode("utf-8") + b"\0" + digest)
            evidence["sourceFiles"].append({"path": relative, "sha256": digest.hex()})
        evidence["sourceSnapshotSha256"] = snapshot.hexdigest()
        archive = output / "source-snapshot.zip"
        with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED) as bundle:
            for source_file in evidence["sourceFiles"]:
                bundle.write(worktree / source_file["path"], source_file["path"])
        evidence["sourceArchiveSha256"] = hashlib.sha256(archive.read_bytes()).hexdigest()
        # Validate every site before spending time compiling. A stale site is an error, not an exclusion.
        sources = {}
        for entry in all_entries:
            path = (worktree / entry["file"]).resolve()
            if not path.is_relative_to(worktree):
                raise ValueError("Mutation path escapes the isolated workspace.")
            if path not in sources:
                sources[path] = path.read_text(encoding="utf-8")
            mutate(sources[path], entry)
        with (output / "restore.log").open("w", encoding="utf-8") as log:
            subprocess.run(["dotnet", "restore", TEST_PROJECT],
                           cwd=worktree, stdout=log, stderr=subprocess.STDOUT, check=True, timeout=args.timeout)
        # Build the tests once. Each fault then recompiles only the library and runs with --no-build.
        started = time.monotonic()
        built = build_tests(worktree, output / "build.log", args.baseline_timeout)
        evidence["testBuild"] = {"exitCode": built, "seconds": time.monotonic() - started}
        if built != 0:
            raise RuntimeError("The unchanged snapshot did not build. No mutation kills can be credited.")
        baseline_library = worktree / "baseline-library"
        baseline_library.mkdir()
        for name in LIBRARY_FILES:
            shutil.copy2(worktree / TEST_OUTPUT / name, baseline_library / name)
        baseline_digest = library_digest(baseline_library)
        if library_digest(worktree / LIBRARY_OUTPUT) != baseline_digest:
            raise RuntimeError("The test output does not hold the library the build produced.")
        evidence["baselineLibraryDigest"] = baseline_digest
        baseline_filter = "|".join(sorted({e["filter"] for e in entries}))
        baseline = run_tests(worktree, output / "baseline", baseline_filter, args.baseline_timeout)
        evidence["baseline"] = baseline
        if baseline["outcome"] != "passed":
            raise RuntimeError("The unchanged snapshot did not pass. No mutation kills can be credited.")
        for entry in entries:
            path = worktree / entry["file"]
            original = path.read_bytes()
            if mutates_generator(entry):
                # The warm server loaded the generator DLL and keeps it open on Windows, so the
                # generator could not be rebuilt over it.
                stop_compiler_server(worktree)
            try:
                path.write_text(mutate(original.decode("utf-8").replace("\r\n", "\n"), entry), encoding="utf-8")
                result = run_mutant(worktree, output / entry["id"], entry, baseline_digest, args.timeout)
            finally:
                path.write_bytes(original)
                if mutates_generator(entry) and rebuild_generator(
                        worktree, output / entry["id"] / "generator-restore.log", args.timeout) != 0:
                    raise RuntimeError("Could not rebuild the unmutated source generator.")
            disposition = {"failed": "killed", "passed": "survived"}.get(result["outcome"], "inconclusive")
            evidence["mutations"].append({"id": entry["id"], "module": entry["module"], "disposition": disposition, **result})
            print(f"{entry['id']}: {disposition}", flush=True)
        evidence["selectedComplete"] = campaign_complete(entries, evidence["mutations"])
        evidence["complete"] = not requested and campaign_complete(all_entries, evidence["mutations"])
        return 0 if evidence["selectedComplete"] else 1
    finally:
        (output / "evidence.json").write_text(json.dumps(evidence, indent=2), encoding="utf-8")
        try:
            stop_compiler_server(worktree)
        finally:
            # Verify the resolved temporary target before recursive cleanup on Windows or Unix.
            if worktree.parent != temp_root or not worktree.name.startswith("si-critical-"):
                raise RuntimeError("Refusing cleanup outside the verified temporary workspace.")
            shutil.rmtree(worktree)


if __name__ == "__main__":
    raise SystemExit(main())
