"""Choose which critical faults a CI run must execute, and record why.

A full sweep runs every manifest fault. A pull-request run selects only the faults a change can
affect: faults whose mutated source file the change touches, and faults whose test filter
reaches a test class declared in a changed test file. A change to the manifest, the mutation
tooling, its workflow, or the shared build configuration forces the full sweep, because it can
alter the outcome of every fault.
"""
import argparse
import json
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys

from run_critical_mutations import load_manifest, manifest_digest, shard_matrix

FULL_SWEEP_PATHS = frozenset({
    "tools/critical-mutations.json",
    "tools/run_critical_mutations.py",
    "tools/merge_critical_mutations.py",
    "tools/plan_critical_mutations.py",
    "tools/report_critical_mutations.py",
    "tools/tests/test_critical_mutations.py",
    "tools/tests/test_mutation_shards.py",
    "tools/tests/test_plan_critical_mutations.py",
    "tools/tests/test_report_critical_mutations.py",
    "tests/critical-mutations.runsettings",
    ".github/workflows/critical-correctness.yml",
    # The test project every fault runs, and the example project it also references.
    "tests/OoplesFinance.StockIndicators.Tests.Unit.csproj",
    "examples/OoplesFinance.StockIndicators.FXMacroData/OoplesFinance.StockIndicators.FXMacroData.csproj",
    "global.json",
    "NuGet.config",
    "nuget.config",
})
# Build inputs shared by every fault: the library's project files and repository-wide MSBuild imports.
FULL_SWEEP_NAMES = frozenset({"Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"})
FULL_SWEEP_SUFFIXES = (".csproj", ".props", ".targets")

# Matched against a stripped clause, so no lazy group has to backtrack against trailing whitespace.
CLAUSE = re.compile(r"^(?P<property>\w+)\s*(?P<operator>!?[~=])\s*(?P<value>.*)$")
NAMESPACE = re.compile(r"^\s*namespace\s+([A-Za-z_][\w.]*)", re.MULTILINE)
TYPE = re.compile(r"\b(?:class|record|struct)\s+([A-Za-z_]\w*)")


def git(repo, *args):
    return subprocess.run(["git", *args], cwd=repo, capture_output=True, text=True, check=True).stdout


def changed_files(repo, base, head="HEAD"):
    """Paths the change adds, edits, or removes, measured from where it left the base."""
    merge_base = git(repo, "merge-base", base, head).strip()
    names = git(repo, "diff", "--name-only", "--no-renames", "-z", merge_base, head)
    return merge_base, sorted({name for name in names.split("\0") if name})


def full_sweep_triggers(paths):
    triggers = []
    for path in paths:
        name = PurePosixPath(path).name
        if path in FULL_SWEEP_PATHS or name in FULL_SWEEP_NAMES or (
                path.startswith("src/") and name.endswith(FULL_SWEEP_SUFFIXES)):
            triggers.append(path)
    return triggers


def declared_test_types(source):
    """Fully qualified names of the types a test file declares, under its first namespace."""
    match = NAMESPACE.search(source)
    namespace = match.group(1) if match else ""
    return sorted({f"{namespace}.{name}" if namespace else name for name in TYPE.findall(source)})


def clause_reaches(value, type_name):
    """True when a FullyQualifiedName~value clause can match some test method of the type.

    A test's name is type_name + "." + method, so the value matches when it lies inside the
    type name and its separator, or when it starts inside them and runs on into a method name.
    """
    qualified = type_name + "."
    return value in qualified or any(value.startswith(qualified[i:]) for i in range(len(qualified)))


def filter_reaches(test_filter, type_names):
    """Whether any positive clause of a VSTest filter can select a test in the given types.

    Negated clauses only remove tests, so they never widen a selection. A clause on any other
    property cannot be attributed to a type, so it selects conservatively.
    """
    for alternative in test_filter.split("|"):
        for clause in alternative.replace("(", " ").replace(")", " ").split("&"):
            match = CLAUSE.match(clause.strip())
            if match is None:
                if clause.strip():
                    return True
                continue
            if match["operator"].startswith("!"):
                continue
            if match["property"] != "FullyQualifiedName":
                return True
            value = match["value"]
            if match["operator"] == "=":
                if any(value.startswith(name + ".") for name in type_names):
                    return True
            elif any(clause_reaches(value, name) for name in type_names):
                return True
    return False


def changed_test_types(repo, merge_base, paths):
    """Types declared by every changed C# file outside the library, before or after the change."""
    types = set()
    for path in paths:
        if not path.endswith(".cs") or path.startswith("src/"):
            continue
        for revision in (merge_base, "HEAD"):
            try:
                source = git(repo, "show", f"{revision}:{path}")
            except subprocess.CalledProcessError:
                continue  # Added or removed by the change: the other side declares the types.
            types.update(declared_test_types(source))
    return sorted(types)


def plan(repo, entries, scope, base=None):
    selection = {"mode": scope, "manifestSha256": manifest_digest(entries), "manifestSize": len(entries)}
    if scope == "full":
        selection.update(reason="Full sweep of every manifest fault.",
                         mutationIds=[entry["id"] for entry in entries])
        return selection
    if scope != "pull-request" or not base:
        raise ValueError("A pull-request plan needs the base commit it is measured against.")
    merge_base, paths = changed_files(repo, base)
    triggers = full_sweep_triggers(paths)
    selection.update(base=merge_base, changedFiles=paths, fullSweepTriggers=triggers)
    if triggers:
        selection.update(mode="full", reason="The change touches the mutation manifest, its tooling or workflow, "
                                             "or shared build configuration, so every fault runs.",
                         mutationIds=[entry["id"] for entry in entries])
        return selection
    changed = set(paths)
    types = changed_test_types(repo, merge_base, paths)
    by_source = [entry["id"] for entry in entries if entry["file"] in changed]
    by_test = [entry["id"] for entry in entries if types and filter_reaches(entry["filter"], types)]
    selected = set(by_source) | set(by_test)
    selection.update(reason="Faults in changed source files, and faults whose tests are in changed test files.",
                     changedTestTypes=types, selectedBySource=len(by_source), selectedByTests=len(by_test),
                     mutationIds=[entry["id"] for entry in entries if entry["id"] in selected])
    return selection


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--scope", choices=["full", "pull-request"], required=True)
    parser.add_argument("--base", help="Base commit of the pull request.")
    parser.add_argument("--output", required=True, help="Where to write the selection record.")
    parser.add_argument("--github-output", help="Append matrix, selected, mode and shards for later jobs.")
    args = parser.parse_args()
    repo = Path(__file__).resolve().parent.parent
    entries = load_manifest(repo)
    selection = plan(repo, entries, args.scope, args.base)
    output = Path(args.output)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(selection, indent=2), encoding="utf-8")
    selected = [entry for entry in entries if entry["id"] in set(selection["mutationIds"])]
    matrix = shard_matrix(selected) if selected else {"include": []}
    print(f"{selection['mode']}: {len(selected)} of {len(entries)} faults selected. {selection['reason']}")
    for trigger in selection.get("fullSweepTriggers", []):
        print(f"  full sweep required by {trigger}")
    if args.github_output:
        with open(args.github_output, "a", encoding="utf-8") as sink:
            sink.write(f"matrix={json.dumps(matrix)}\nselected={len(selected)}\nmode={selection['mode']}\n"
                       f"shards={len(matrix['include'])}\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
