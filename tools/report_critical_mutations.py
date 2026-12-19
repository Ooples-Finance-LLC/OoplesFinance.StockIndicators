"""Summarise a full critical-mutation sweep for the nightly issue.

Lists every fault that survived or was inconclusive, every selected fault that never reported,
and every shard that produced no evidence or failed its baseline. A sweep is clean only when
the gate succeeded and none of these occurred.
"""
import argparse
import json
from pathlib import Path
import re
import sys

SHARD = re.compile(r"critical-mutation-shard-(\d+)$")


def summarise(root, expected_shards, gate_result):
    problems, faults = [], []
    found = {}
    # One matching artifact is extracted into the root itself rather than into its own folder, which
    # also happens when only one shard of several uploaded. The evidence names its own shard.
    lone = Path(root) / "evidence.json"
    if lone.exists():
        try:
            lone_evidence = json.loads(lone.read_text(encoding="utf-8"))
        except ValueError:
            lone_evidence = None
        index = lone_evidence.get("shardIndex", 0) if isinstance(lone_evidence, dict) else 0
        found[index if isinstance(index, int) else 0] = Path(root)
    for directory in sorted(Path(root).glob("critical-mutation-shard-*")):
        match = SHARD.search(directory.name)
        if match:
            found[int(match.group(1))] = directory
    for index in range(expected_shards):
        directory = found.get(index)
        evidence_path = directory / "evidence.json" if directory else None
        if evidence_path is None or not evidence_path.exists():
            problems.append(f"Shard {index} produced no evidence.")
            continue
        try:
            evidence = json.loads(evidence_path.read_text(encoding="utf-8"))
        except ValueError as error:
            # A shard stopped while writing its evidence: report it, and still report every other shard.
            problems.append(f"Shard {index} left evidence that is not valid JSON ({error.msg}).")
            continue
        if not isinstance(evidence, dict):
            problems.append(f"Shard {index} left evidence that is not a JSON object.")
            continue
        baseline = evidence.get("baseline") or {}
        if baseline.get("outcome") != "passed":
            problems.append(f"Shard {index}: the unchanged source did not build and pass "
                            f"({baseline.get('outcome', 'not run')}), so none of its faults were judged.")
            continue
        reported = {mutation["id"]: mutation for mutation in evidence.get("mutations", [])}
        for identifier in evidence.get("selectedMutationIds", []):
            mutation = reported.get(identifier)
            if mutation is None:
                faults.append((identifier, "not run", f"shard {index} stopped first"))
            elif mutation["disposition"] != "killed":
                faults.append((identifier, mutation["disposition"], mutation.get("reason", "tests passed")
                               if mutation["disposition"] == "survived" else mutation.get("reason", "no complete test result")))
    if gate_result != "success" and not problems and not faults:
        problems.append(f"The critical-mutations gate reported {gate_result}.")
    return problems, faults


# GitHub refuses an issue body over 65,536 characters; keep well under it and point at the run.
MAX_BODY = 60_000


def render(problems, faults, run_url):
    lines = ["The nightly full critical-mutation sweep did not kill every fault.", ""]
    if run_url:
        lines += [f"Run: {run_url}", ""]
    tail = [f"- {problem}" for problem in problems]
    if faults:
        lines += ["| Fault | Result | Detail |", "| --- | --- | --- |"]
        rows = [f"| `{identifier}` | {result} | {detail} |" for identifier, result, detail in sorted(faults)]
        budget = MAX_BODY - len("\n".join(lines + tail)) - 200
        shown = 0
        for row in rows:
            if budget - len(row) - 1 < 0:
                break
            lines.append(row)
            budget -= len(row) + 1
            shown += 1
        if shown < len(rows):
            lines.append("")
            lines.append(f"{len(rows) - shown} more fault(s) not listed here; the shard evidence in the run has all of them.")
        lines.append("")
    lines += tail
    return "\n".join(lines).rstrip() + "\n"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--input", required=True, help="Directory holding the downloaded shard artifacts.")
    parser.add_argument("--expected-shards", type=int, required=True)
    parser.add_argument("--gate-result", required=True)
    parser.add_argument("--run-url", default="")
    parser.add_argument("--output", required=True, help="Where to write the issue body when the sweep is not clean.")
    args = parser.parse_args()
    problems, faults = summarise(args.input, args.expected_shards, args.gate_result)
    if not problems and not faults:
        print("clean")
        return 0
    Path(args.output).write_text(render(problems, faults, args.run_url), encoding="utf-8")
    print(f"{len(faults)} fault(s) not killed, {len(problems)} other problem(s)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
