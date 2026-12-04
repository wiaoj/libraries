#!/usr/bin/env python3
"""Verify release scope and exercise the same version entry point as the workflow."""

import argparse
import json
import subprocess
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
RELEASE = ROOT / ".github" / "release"


def path_set(items, source):
    paths = [item.replace("\\", "/") for item in items]
    if len(paths) != len(set(paths)):
        raise ValueError(f"{source} contains duplicate paths")
    return set(paths)


def verify_scope(solution_text, filter_text, exclusions_text, tracked_sources):
    solution = {
        element.attrib["Path"].replace("\\", "/")
        for element in ET.fromstring(solution_text).iter("Project")
    }
    release_filter = json.loads(filter_text)["solution"]
    if release_filter["path"] != "Wiaoj.Libs.slnx":
        raise ValueError("Publish filter must reference Wiaoj.Libs.slnx")
    included = path_set(release_filter["projects"], "Publish filter")
    excluded = path_set(
        (line.strip() for line in exclusions_text.splitlines()
         if line.strip() and not line.lstrip().startswith("#")),
        "Release exclusions",
    )
    declared = included | excluded
    if not included or included & excluded:
        raise ValueError(f"Empty publish filter or conflicting projects: {sorted(included & excluded)}")
    if declared != tracked_sources:
        raise ValueError(
            f"Unclassified source projects: {sorted(tracked_sources - declared)}; "
            f"stale/non-source entries: {sorted(declared - tracked_sources)}"
        )
    if not included <= solution:
        raise ValueError(f"Publish projects missing from the solution: {sorted(included - solution)}")
    return len(included), len(excluded)


def verify_version(command):
    valid = [
        ("workflow_dispatch", "1.0.2", "refs/heads/main", "12", "1.0.2", "1.0.2"),
        ("workflow_dispatch", "0.0.1-alpha.1", "refs/heads/main", "1", "0.0.1-alpha.1", "0.0.1"),
        ("workflow_dispatch", "1.2.3+build.01", "refs/heads/main", "3", "1.2.3+build.01", "1.2.3"),
        ("push", "", "refs/tags/v2.0.0-rc.0+build", "42", "2.0.0-rc.0+build", "2.0.0"),
        ("workflow_dispatch", "65534.0.0", "refs/heads/main", "65535", "65534.0.0", "65534.0.0"),
    ]
    invalid = [
        ("workflow_dispatch", version, "refs/heads/main", "12")
        for version in ("", "1.2", "1.2.3.4", "01.2.3", "1.2.3-alpha.01",
                        "1.2.3-alpha..one", "1.2.3+", " 1.2.3", "1.2.3 ", "65535.0.0")
    ] + [
        ("workflow_dispatch", "1.2.3", "refs/heads/main", "0"),
        ("workflow_dispatch", "1.2.3", "refs/heads/main", "65536"),
        ("push", "", "refs/heads/main", "12"),
        ("push", "", "refs/tags/1.2.3", "12"),
        ("schedule", "", "refs/heads/main", "12"),
    ]
    for event, request, ref, number, version, base in valid:
        run = subprocess.run([*command, event, request, ref, number], capture_output=True, text=True)
        expected = f"VERSION={version}\nBASE_VERSION={base}\nFILE_VERSION={base}.{number}\n"
        if run.returncode or run.stdout != expected:
            raise ValueError(f"Expected validated records for {event} {version}, got {run}")
    for args in invalid:
        run = subprocess.run([*command, *args], capture_output=True, text=True)
        if run.returncode == 0 or run.stdout:
            raise ValueError(f"Expected rejection without partial records for {args}, got {run}")
    return len(valid), len(invalid)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--scope", action="store_true")
    mode.add_argument("--version", action="store_true")
    args = parser.parse_args()

    if args.version:
        accepted, rejected = verify_version(["bash", str(RELEASE / "version.sh")])
        print(f"Release version checks: {accepted} accepted, {rejected} rejected.")
    else:
        tracked = subprocess.check_output(["git", "ls-files", "-z", "--", "src"], cwd=ROOT).decode().split("\0")
        included, excluded = verify_scope(
            (ROOT / "Wiaoj.Libs.slnx").read_text(encoding="utf-8-sig"),
            (ROOT / "Wiaoj.Publish.slnf").read_text(encoding="utf-8-sig"),
            (RELEASE / "exclusions.txt").read_text(encoding="utf-8-sig"),
            {path for path in tracked if path.endswith(".csproj")},
        )
        print(f"Release scope: {included} included, {excluded} excluded.")


if __name__ == "__main__":
    main()
