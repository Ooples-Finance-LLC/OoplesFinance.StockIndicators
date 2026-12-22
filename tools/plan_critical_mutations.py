"""Choose which critical faults a CI run must execute, and record why.

A full sweep runs every manifest fault. A pull-request run selects only the faults a change can
affect: faults whose mutated source file the change touches, and faults whose test filter
reaches a test class declared in a changed test file. A change to the manifest, the mutation
tooling, its workflow, or the shared build configuration forces the full sweep, because it can
alter the outcome of every fault.

A requested run executes only the faults named by hand, to check a repair. It is never a gate: its
evidence is always marked partial, whatever it covers.
"""
import argparse
import json
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys

from run_critical_mutations import load_manifest, manifest_digest, select_entries, shard_matrix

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
})
# NuGet reads its configuration file whatever the spelling's case, and so does every restore on Windows.
NUGET_CONFIG = "nuget.config"
# Build inputs shared by every fault: the library's project files and repository-wide MSBuild imports.
FULL_SWEEP_NAMES = frozenset({"Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"})
FULL_SWEEP_SUFFIXES = (".csproj", ".props", ".targets")

# Matched against a stripped clause, so no lazy group has to backtrack against trailing whitespace.
CLAUSE = re.compile(r"^(?P<property>\w+)\s*(?P<operator>!?[~=])\s*(?P<value>.*)$")
# Comments and string literals are blanked first, so braces and keywords inside them do not count.
NOISE = re.compile(r'//[^\n]*|/\*.*?\*/|@"(?:[^"]|"")*"|"(?:[^"\\\n]|\\.)*"|\'(?:[^\'\\\n]|\\.)*\'', re.DOTALL)
# A namespace or type declaration, or a brace or semicolon that opens or ends one.
SCOPE = re.compile(r"\bnamespace\s+(?P<namespace>[A-Za-z_][\w.]*)|\b(?:class|record|struct)\s+(?P<type>[A-Za-z_]\w*)|(?P<token>[{};])")
# A method declaration: a name, optional type parameters, then its parameter list, after a return type.
METHOD = re.compile(r"\b(?:void|Task|ValueTask|(?:Value)?Task<[^>]*>)\s+([A-Za-z_]\w*)\s*(?:<[^<>()]*>)?\s*\(")
TEST_ATTRIBUTE = re.compile(r"\[\s*(?:Fact|Theory|SkippableFact|SkippableTheory)\b")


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
        if path in FULL_SWEEP_PATHS or name in FULL_SWEEP_NAMES or path.lower() == NUGET_CONFIG or (
                path.startswith("src/") and name.endswith(FULL_SWEEP_SUFFIXES)):
            triggers.append(path)
    return triggers


def declared_test_types(source):
    """Fully qualified names of the types a test file declares, each under its own namespaces.

    A nested type is named both as the test adapter reports it (Outer+Inner) and with a dot,
    so a filter written either way reaches it: extra names can only select more faults.
    """
    code = NOISE.sub(lambda match: " " * len(match.group(0)), source)
    names, scopes, pending, file_namespace = set(), [], None, ""
    for match in SCOPE.finditer(code):
        if match.group("namespace"):
            pending = ("namespace", match.group("namespace"))
        elif match.group("type"):
            namespaces = [file_namespace] + [name for kind, name in scopes if kind == "namespace"]
            namespace = ".".join(part for part in namespaces if part)
            outer = [name for kind, name in scopes if kind == "type"]
            prefix = f"{namespace}." if namespace else ""
            names.add(prefix + "+".join(outer + [match.group("type")]))
            names.add(prefix + ".".join(outer + [match.group("type")]))
            pending = ("type", match.group("type"))
        elif match.group("token") == "{":
            scopes.append(pending or ("block", ""))
            pending = None
        elif match.group("token") == "}":
            if scopes:
                scopes.pop()
        elif pending is not None:
            # "namespace X;" scopes the rest of the file; "record R(...);" declares a type with no body.
            if pending[0] == "namespace" and not scopes:
                file_namespace = pending[1]
            pending = None
    return sorted(names)


def declared_test_names(source):
    """Type names, and every Type.Method a test in the file could be named, under its namespaces.

    Which type owns which method is not parsed, so each method is paired with every type the file
    declares: that can only select more faults, never fewer.
    """
    types = declared_test_types(source)
    methods = set(METHOD.findall(source))
    return sorted(set(types) | {f"{name}.{method}" for name in types for method in methods})


def clause_reaches(value, type_name):
    """True when a FullyQualifiedName~value clause can match some test method of the type.

    A test's name is type_name + "." + method, so the value matches when it lies inside the
    type name and its separator, or when it starts inside them and runs on into a method name.
    """
    # VSTest compares FullyQualifiedName without regard to case.
    value, qualified = value.casefold(), type_name.casefold() + "."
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
                if any(value.casefold() == name.casefold() or value.casefold().startswith(name.casefold() + ".")
                       for name in type_names):
                    return True
            elif any(clause_reaches(value, name) for name in type_names):
                return True
    return False


def changed_test_types(repo, merge_base, paths):
    """Types and Type.Method names declared by every changed C# file outside the library, before or after."""
    types = set()
    for path in paths:
        if not path.endswith(".cs") or path.startswith("src/"):
            continue
        for revision in (merge_base, "HEAD"):
            try:
                source = git(repo, "show", f"{revision}:{path}")
            except subprocess.CalledProcessError:
                continue  # Added or removed by the change: the other side declares the types.
            types.update(declared_test_names(source))
    return sorted(types)


def shared_test_inputs(repo, merge_base, paths):
    """Changed files under tests/ that any fault's tests may read but no filter can name.

    A C# file there that declares no test is a helper or fixture (GlobalTestData, a shared base class), and
    a non-C# file is test data. Either can change whether a fault is killed without being named by its
    filter, so either forces the full sweep.
    """
    shared = []
    for path in paths:
        if not path.startswith("tests/") or path.endswith(".md"):
            continue
        if not path.endswith(".cs"):
            shared.append(path)
            continue
        declares_tests = False
        names = set()
        for revision in (merge_base, "HEAD"):
            try:
                source = git(repo, "show", f"{revision}:{path}")
            except subprocess.CalledProcessError:
                continue
            declares_tests = declares_tests or TEST_ATTRIBUTE.search(source) is not None
            names.update(name.replace("+", ".").split(".")[-1] for name in declared_test_types(source))
        if not declares_tests or referenced_elsewhere(repo, path, names):
            shared.append(path)
    return shared


def referenced_elsewhere(repo, path, names):
    """Whether another test file names a type this one declares, and so may call a helper it defines.

    A file that declares tests can still hold helpers other test classes call, such as a route check a
    sibling suite reuses; a change there reaches tests no filter on this file's types would name.
    """
    if not names:
        return False
    pattern = re.compile(r"\b(?:" + "|".join(re.escape(name) for name in sorted(names)) + r")\b")
    for other in git(repo, "ls-files", "-z", "--", "tests/*.cs").split("\0"):
        if not other or other == path:
            continue
        try:
            text = (Path(repo) / other).read_text(encoding="utf-8", errors="replace")
        except OSError:
            continue
        if pattern.search(NOISE.sub(" ", text)):
            return True
    return False


def shared_production_inputs(entries, paths):
    """Changed library sources that no fault lives in.

    A helper such as ExactInteger carries no fault of its own, yet every fault in a file that uses it can be
    killed or survive differently once it changes, and no file or filter attributes those faults to it. Such a
    change forces the full sweep; a change to a file that holds faults selects those faults.
    """
    fault_files = {entry["file"] for entry in entries}
    return [path for path in paths
            if path.startswith("src/") and path.endswith(".cs") and path not in fault_files]


def requested_ids(text, entries):
    """The faults named in a comma- or whitespace-separated list. Anything but distinct manifest IDs is an error."""
    names = [name for name in re.split(r"[\s,]+", text) if name]
    if not names:
        raise ValueError("The request names no mutation ID.")
    malformed = [name for name in names if not re.fullmatch(r"[A-Za-z0-9_-]+", name)]
    if malformed:
        raise ValueError(f"Malformed mutation IDs: {malformed}")
    repeated = sorted({name for name in names if names.count(name) > 1})
    if repeated:
        raise ValueError(f"Repeated mutation IDs: {repeated}")
    unknown = sorted(set(names) - {entry["id"] for entry in entries})
    if unknown:
        raise ValueError(f"Unknown mutation IDs: {unknown}")
    return [entry["id"] for entry in select_entries(entries, names)]


def plan(repo, entries, scope, base=None, requested=None):
    selection = {"mode": scope, "manifestSha256": manifest_digest(entries), "manifestSize": len(entries)}
    if requested is not None:
        selection.update(mode="requested", reason="Faults named by hand for a partial run.",
                         mutationIds=requested_ids(requested, entries))
        return selection
    if scope == "full":
        selection.update(reason="Full sweep of every manifest fault.",
                         mutationIds=[entry["id"] for entry in entries])
        return selection
    if scope != "pull-request" or not base:
        raise ValueError("A pull-request plan needs the base commit it is measured against.")
    merge_base, paths = changed_files(repo, base)
    triggers = (full_sweep_triggers(paths) + shared_test_inputs(repo, merge_base, paths)
                + shared_production_inputs(entries, paths))
    selection.update(base=merge_base, changedFiles=paths, fullSweepTriggers=triggers)
    if triggers:
        selection.update(mode="full", reason="The change touches the mutation manifest, its tooling or workflow, "
                                             "shared build configuration, shared test helpers or data, or a library "
                                             "source with no fault of its own that faults elsewhere may depend on, "
                                             "so every fault runs.",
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
    parser.add_argument("--requested", help="Run only these comma- or whitespace-separated IDs, as a partial run.")
    parser.add_argument("--output", required=True, help="Where to write the selection record.")
    parser.add_argument("--github-output", help="Append matrix, selected, mode and shards for later jobs.")
    args = parser.parse_args()
    repo = Path(__file__).resolve().parent.parent
    entries = load_manifest(repo)
    selection = plan(repo, entries, args.scope, args.base, args.requested)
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
