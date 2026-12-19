#!/usr/bin/env python3
"""Refresh or check #577's tracked inventory without building or publishing."""

import argparse
import csv
import json
import subprocess
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import PurePosixPath

from verify import RELEASE, ROOT, verify_scope

INVENTORY = ROOT / "docs" / "epics" / "577-builder-inventory.tsv"
FACTS = ("Project", "Family", "Release filter", "Packing shape", "Direct declared dependencies", "Candidate registration files")
REVIEW = ("Role", "Verified public entry and callback", "DI and identity", "Compatibility and next step", "PR")
PENDING = "Not yet reviewed"
COLUMNS = FACTS + REVIEW
EMBEDDED = {
    "Wiaoj.Identifiers.CodeFixes": "Wiaoj.Identifiers.Abstractions",
    "Wiaoj.Identifiers.Generators": "Wiaoj.Identifiers.Abstractions",
}


def project_facts(tracked, solution, filter_text, exclusions, read):
    sources = sorted(path for path in tracked if path.endswith(".csproj"))
    verify_scope(solution, filter_text, exclusions, set(sources))
    included = {
        path.replace("\\", "/") for path in json.loads(filter_text)["solution"]["projects"]
    }
    folders = {PurePosixPath(path).parent: path for path in sources}
    candidates = defaultdict(list)
    for name in sorted(tracked):
        path = PurePosixPath(name)
        if path.suffix != ".cs" or not path.name.split(".", 1)[0].endswith(
            ("Builder", "BuilderExtensions", "Options", "ServiceCollectionExtensions", "RegistrationExtensions")
        ):
            continue
        for parent in path.parents:
            if parent in folders:
                candidates[folders[parent]].append(path.relative_to(parent).as_posix())
                break

    result = []
    for project in sources:
        path = PurePosixPath(project)
        xml = ET.fromstring(read(project))
        nonpackable = any(
            node.text and node.text.strip().lower() == "false" and not node.attrib
            for group in xml.findall("PropertyGroup") if not group.attrib
            for node in group.findall("IsPackable")
        )
        if path.stem in EMBEDDED:
            disposition = f"Embedded in {EMBEDDED[path.stem]}"
            if not nonpackable:
                raise ValueError(f"Expected an explicitly non-packable embedded project: {project}")
        elif nonpackable:
            disposition = "Non-packable tooling/test support"
        else:
            disposition = "Standalone candidate (literal project metadata)"
        project_refs = {
            PurePosixPath(node.attrib["Include"].replace("\\", "/")).stem
            for node in xml.iter("ProjectReference") if "Include" in node.attrib
        }
        package_refs = {node.attrib["Include"] for node in xml.iter("PackageReference") if "Include" in node.attrib}
        framework_refs = {node.attrib["Include"] for node in xml.iter("FrameworkReference") if "Include" in node.attrib}
        dependencies = sorted(project_refs | {f"package:{name}" for name in package_refs}
                              | {f"framework:{name}" for name in framework_refs})
        result.append(dict(zip(FACTS, (
            project, path.parts[1], "Included" if project in included else "Excluded",
            disposition, "; ".join(dependencies) or "-",
            "; ".join(candidates[project]) or "-"
        ))))
    return result


def read_rows(stream):
    reader = csv.DictReader(stream, delimiter="\t")
    if tuple(reader.fieldnames or ()) != COLUMNS:
        raise ValueError("Builder inventory columns do not match the tracked schema")
    rows = {}
    for row in reader:
        if set(row) != set(COLUMNS) or any(not value or value != value.strip() for value in row.values()):
            raise ValueError(f"Incomplete or malformed row at line {reader.line_num}")
        if row["Project"] in rows:
            raise ValueError(f"Duplicate builder inventory row: {row['Project']}")
        rows[row["Project"]] = row
    return rows


def check(facts, rows):
    expected = {row["Project"]: row for row in facts}
    missing = sorted(expected.keys() - rows.keys())
    extra = sorted(rows.keys() - expected.keys())
    stale = sorted(
        path for path in expected.keys() & rows.keys()
        if any(rows[path][key] != expected[path][key] for key in FACTS)
    )
    if missing or extra or stale:
        raise ValueError(
            f"Builder inventory drift: missing={missing}; stale facts={stale}; extra={extra}. "
            "Run --refresh and review the changed rows."
        )


def read(path):
    return (ROOT / path).read_text(encoding="utf-8-sig")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--refresh", action="store_true", help="Update facts; retain existing review notes")
    args = parser.parse_args()
    tracked = subprocess.check_output(["git", "ls-files", "-z", "--", "src"], cwd=ROOT).decode("utf-8")
    facts = project_facts(
        set(tracked.split("\0")) - {""}, read("Wiaoj.Libs.slnx"),
        read("Wiaoj.Publish.slnf"), (RELEASE / "exclusions.txt").read_text(encoding="utf-8-sig"), read,
    )
    rows = {}
    if INVENTORY.exists():
        with INVENTORY.open(encoding="utf-8-sig", newline="") as stream:
            rows = read_rows(stream)
    if args.refresh:
        with INVENTORY.open("w", encoding="utf-8", newline="") as stream:
            writer = csv.DictWriter(stream, COLUMNS, delimiter="\t", lineterminator="\n")
            writer.writeheader()
            for fact in facts:
                old = rows.get(fact["Project"], {})
                unchanged = old and all(old[key] == fact[key] for key in FACTS)
                notes = {key: old[key] if unchanged else PENDING for key in REVIEW}
                writer.writerow(fact | notes)
        with INVENTORY.open(encoding="utf-8", newline="") as stream:
            rows = read_rows(stream)
    check(facts, rows)
    pending = sum(any(row[key] == PENDING for key in REVIEW) for row in rows.values())
    print(f"Builder inventory: {len(facts)} source projects accounted for; {pending} rows await manual review.")


if __name__ == "__main__":
    main()
