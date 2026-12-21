"""Require complete, source-identical mutation shards with independently checked TRX evidence."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import zipfile

from run_critical_mutations import campaign_complete, manifest_digest, select_entries, test_outcome


def verify_snapshot(directory, evidence):
    archive = directory / "source-snapshot.zip"
    if hashlib.sha256(archive.read_bytes()).hexdigest() != evidence["sourceArchiveSha256"]:
        raise ValueError("Source archive hash mismatch.")
    files = evidence["sourceFiles"]
    names = [item["path"] for item in files]
    if not names or names != sorted(set(names)):
        raise ValueError("Source files must be nonempty, unique and sorted.")
    digest = hashlib.sha256()
    with zipfile.ZipFile(archive) as bundle:
        if sorted(bundle.namelist()) != names:
            raise ValueError("Source archive membership mismatch.")
        for item in files:
            actual = hashlib.sha256(bundle.read(item["path"])).digest()
            if actual.hex() != item["sha256"]:
                raise ValueError("Source file hash mismatch.")
            digest.update(item["path"].encode("utf-8") + b"\0" + actual)
    if digest.hexdigest() != evidence["sourceSnapshotSha256"]:
        raise ValueError("Source snapshot hash mismatch.")
    return digest.hexdigest()


def expected_faults(manifest, selection):
    """The faults this run must cover: the whole manifest, or exactly the planned selection."""
    if selection is None:
        return manifest
    if selection.get("mode") not in ("full", "pull-request", "requested"):
        raise ValueError("The selection names no known scope.")
    if selection.get("manifestSha256") != manifest_digest(manifest):
        raise ValueError("The selection was planned against a different manifest.")
    identifiers = selection.get("mutationIds")
    if not isinstance(identifiers, list):
        raise ValueError("The selection must list its faults.")
    if selection.get("mode") == "full":
        if identifiers != [entry["id"] for entry in manifest]:
            raise ValueError("A full selection must name every manifest fault in manifest order.")
        return manifest
    if selection.get("mode") == "requested" and not identifiers:
        raise ValueError("A requested run must name at least one fault.")
    return select_entries(manifest, identifiers) if identifiers else []


def requested(selection):
    """Whether the faults were named by hand. Such a run is partial evidence even if it names every fault."""
    return selection is not None and selection.get("mode") == "requested"


def coverage_statement(manifest, selection, expected):
    if requested(selection):
        return (f"PARTIAL, not a gate: checked only the {len(expected)} of {len(manifest)} manifest faults "
                "requested by hand.")
    if len(expected) == len(manifest):
        return f"Every one of the {len(manifest)} manifest faults was killed exactly once."
    return (f"Pull-request scope: checked only the {len(expected)} of {len(manifest)} manifest faults the plan "
            f"selected ({selection['reason'].rstrip('.')}). The full manifest is swept nightly and on release.")


def merge_shards(directories, manifest, selection=None):
    if not manifest or len({entry["id"] for entry in manifest}) != len(manifest):
        raise ValueError("Expected manifest must contain distinct faults.")
    if any(not re.fullmatch(r"[A-Za-z0-9_-]+", entry["id"]) for entry in manifest):
        raise ValueError("Mutation IDs must be safe directory names.")
    expected = expected_faults(manifest, selection)
    if not expected:
        if directories:
            raise ValueError("No faults were selected, so no shard evidence may be supplied.")
        return {"scope": "no-selected-faults", "requiredKillRate": 1.0, "manifest": manifest,
                "selection": selection, "shards": [], "mutations": [], "selectedComplete": True, "complete": False,
                "coverage": "Pull-request scope: the change reaches no manifest fault, so none ran. "
                            "The full manifest is swept nightly and on release."}
    results, shards = [], []
    snapshot = None
    for directory in directories:
        evidence = json.loads((directory / "evidence.json").read_text(encoding="utf-8"))
        if evidence["manifest"] != manifest:
            raise ValueError("Shard manifest differs from the expected complete manifest.")
        if selection is not None and evidence.get("selection") != selection:
            raise ValueError("Shard ran a different selection from the plan.")
        current_snapshot = verify_snapshot(directory, evidence)
        if snapshot is not None and snapshot != current_snapshot:
            raise ValueError("Cannot combine different source snapshots.")
        snapshot = current_snapshot
        baseline = evidence["baseline"]
        if (baseline.get("outcome") != "passed" or baseline.get("exitCode") != 0
                or test_outcome(directory / "baseline" / "results.trx") != "passed"):
            raise ValueError("Each shard requires a completed, passing baseline.")
        selected = select_entries(manifest, evidence["selectedMutationIds"])
        mutations = evidence["mutations"]
        if not campaign_complete(selected, mutations):
            raise ValueError("Each selected fault must be killed exactly once.")
        for mutation in mutations:
            if (mutation.get("outcome") != "failed" or mutation.get("exitCode") != 1
                    or test_outcome(directory / mutation["id"] / "results.trx") != "failed"):
                raise ValueError("A mutation requires completed failing tests, not a timeout or build error.")
            if (not evidence.get("baselineLibraryDigest") or not mutation.get("libraryDigest")
                    or mutation["libraryDigest"] == evidence["baselineLibraryDigest"]):
                raise ValueError("A mutation kill requires tests run against a rebuilt, changed library.")
        results.extend(mutations)
        shards.append({"directory": directory.name, "selectedMutationIds": evidence["selectedMutationIds"]})
    if not campaign_complete(expected, results):
        raise ValueError("The selected faults must be covered exactly once across shards."
                         if len(expected) != len(manifest) else
                         "The complete manifest must be covered exactly once across shards.")
    complete = len(expected) == len(manifest) and not requested(selection)
    scope = ("requested-faults-partial" if requested(selection)
             else "reviewed-critical-faults" if complete else "pull-request-selected-faults")
    return {"scope": scope,
            "requiredKillRate": 1.0, "manifest": manifest, "selection": selection,
            "sourceSnapshotSha256": snapshot, "shards": shards, "mutations": results,
            "selectedComplete": True, "complete": complete,
            "coverage": coverage_statement(manifest, selection, expected)}


def shard_directories(root):
    """Every shard's evidence directory.

    download-artifact extracts a pattern that matches one artifact straight into the target path,
    without the per-artifact folder it creates for two or more, so a one-shard run lands at the root.
    """
    if (root / "evidence.json").exists():
        return [root]
    return sorted(path.parent for path in root.glob("*/evidence.json"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--input", required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument("--manifest", default="tools/critical-mutations.json")
    parser.add_argument("--selection", help="The plan_critical_mutations.py record the shards ran.")
    args = parser.parse_args()
    output = Path(args.output)
    if output.exists():
        raise ValueError("Use a fresh merged evidence path.")
    manifest = json.loads(Path(args.manifest).read_text(encoding="utf-8-sig"))
    directories = shard_directories(Path(args.input))
    selection = json.loads(Path(args.selection).read_text(encoding="utf-8")) if args.selection else None
    result = merge_shards(directories, manifest, selection)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(result, indent=2), encoding="utf-8")
    print(f"Verified {len(result['mutations'])} faults across {len(result['shards'])} source-identical shards. "
          f"{result['coverage']}")


if __name__ == "__main__":
    main()
