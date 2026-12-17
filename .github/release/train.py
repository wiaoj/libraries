"""Release checks and metadata for the shared Wiaoj package train."""
import json
import os
import re
import subprocess
import sys
import time
import xml.etree.ElementTree as ET
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import urlopen
from zipfile import ZipFile

FEED = "https://api.nuget.org/v3-flatcontainer"
PROPS = Path("src/Directory.Build.props")
LOG = Path("CHANGELOG.md")


def packages():
    projects = json.loads(Path("Wiaoj.Publish.slnf").read_text())["solution"]["projects"]
    ids = set()
    for project in projects:
        path = Path(project.replace("\\", "/"))
        project_xml = ET.parse(path)
        if project_xml.findtext(".//IsPackable", "true").lower() == "false":
            continue
        name = project_xml.findtext(".//PackageId", path.stem).lower()
        if not re.fullmatch(r"wiaoj\.[a-z0-9_.-]+", name) or name in ids:
            raise ValueError(f"Invalid or duplicate package ID: {name}")
        ids.add(name)
    return sorted(ids)


def precedence(version):
    # version.sh validates inputs. NuGet ignores metadata and prerelease casing.
    core, _, label = version.lower().split("+")[0].partition("-")
    parts = tuple((0, int(p)) if p.isdigit() else (1, p) for p in label.split("."))
    return tuple(map(int, core.split("."))), not label, parts


def manifest(xml, version, sha):
    metadata = ET.fromstring(xml).find("{*}metadata")
    name = metadata.findtext("{*}id").lower()
    repo = metadata.find("{*}repository")
    if (metadata.findtext("{*}version").lower() != version.lower()
            or repo is None or repo.get("commit") != sha):
        raise ValueError(f"{name} does not match {version} at {sha}")
    return name


def check_pack(ids, version, sha, directory):
    found = []
    for path in directory.glob("*.nupkg"):
        with ZipFile(path) as archive:
            spec, = [p for p in archive.namelist() if p.endswith(".nuspec")]
            found.append(manifest(archive.read(spec), version.split("+")[0], sha))
    if sorted(found) != ids:
        raise ValueError(f"Unexpected package set: {set(found) ^ set(ids)} ({len(found)} files)")


def read_feed(path):
    for attempt in range(3):
        try:
            with urlopen(f"{FEED}/{path}", timeout=20) as response:
                return response.read()
        except HTTPError as exc:
            if exc.code == 404:
                return None
            if exc.code != 429 and exc.code < 500:
                raise
            if attempt == 2:
                raise
        except OSError:
            if attempt == 2:
                raise
        time.sleep(2 ** attempt)


def published(name, version, sha):
    xml = read_feed(f"{name}/{version.lower()}/{name}.nuspec")
    if xml is None:
        return False
    if manifest(xml, version, sha) != name:
        raise ValueError(f"Unexpected NuGet identity for {name}")
    return True


def check_version(version, baseline, versions):
    if "+" in version:
        raise ValueError("NuGet strips build metadata. Use a distinct version for publication.")
    if precedence(version) <= precedence(baseline):
        raise ValueError(f"Version must follow the recorded release {baseline}")
    if any(precedence(v) > precedence(version) for v in versions):
        raise ValueError(f"NuGet already contains a newer version than {version}")


def preflight(ids, version, sha):
    baseline = ET.parse(PROPS).findtext(".//Version")
    check_version(version, baseline, [])

    # Older independent Serialization releases reached 1.0.0 before the shared train.
    anchor = "wiaoj.primitives"
    if anchor not in ids:
        raise ValueError("Choose a new release anchor before removing Wiaoj.Primitives")

    def check(name):
        index = read_feed(f"{name}/index.json")
        versions = json.loads(index)["versions"] if index else []
        if name == anchor:
            if not versions:
                raise ValueError("Missing Wiaoj.Primitives release history")
            check_version(version, baseline, versions)
            if any(precedence(baseline) < precedence(v) < precedence(version) for v in versions):
                raise ValueError("Merge the previous release record before publishing again")
        if version.lower() in versions and not published(name, version, sha):
            raise ValueError(f"Cannot verify existing {name}. Retry after NuGet indexing.")

    with ThreadPoolExecutor(6) as pool:
        list(pool.map(check, ids))


def confirm(ids, version, sha, attempts=31):
    pending = ids
    with ThreadPoolExecutor(6) as pool:
        for attempt in range(attempts):
            if attempt:
                time.sleep(20)
            results = pool.map(lambda name: published(name, version, sha), pending)
            pending = [name for name, ok in zip(pending, results) if not ok]
            if not pending:
                return
            print(f"Waiting for NuGet to index {len(pending)} packages", flush=True)
    raise ValueError(f"Missing from NuGet: {pending}. Rerun after indexing.")


def update(props, log, version, date, url):
    old = ET.fromstring(props).findtext(".//Version")
    check_version(version, old, [])
    marker = f"<Version>{old}</Version>"
    if props.count(marker) != 1 or log.count("\n## Unreleased\n") != 1:
        raise ValueError("Expected one shared version and one Unreleased section")
    header, body = log.split("\n## Unreleased\n")
    notes, sep, history = body.partition("\n## ")
    if not sep or f"\n## {version} " in log:
        raise ValueError("Missing release history or duplicate version")
    entry = f"## {version} — published {date}\n\n[Release notes]({url})"
    if notes.strip():
        entry += "\n\n" + notes.strip()
    return (props.replace(marker, f"<Version>{version}</Version>"),
            f"{header}\n## Unreleased\n\n{entry}\n\n## {history}", notes.strip())


def git(*args):
    return subprocess.check_output(["git", *args], text=True).strip()


def check_tag(tag, sha):
    ref = f"refs/tags/{tag}"
    refs = git("ls-remote", "origin", ref, ref + "^{}")
    if refs and refs.splitlines()[-1].split()[0] != sha:
        raise ValueError(f"{tag} already points to another commit")


def main():
    action = sys.argv[1]
    version, sha = os.environ["VERSION"], os.environ["GITHUB_SHA"]
    ids = packages()
    tag = f"v{version}"
    url = f"https://github.com/{os.environ['GITHUB_REPOSITORY']}/releases/tag/{tag}"
    if action == "pack":
        check_pack(ids, version, sha, Path("nupkgs"))
    elif action == "confirm":
        confirm(ids, version, sha)
    elif action in ("preflight", "record"):
        check_tag(tag, sha)
        props, log, notes = update(PROPS.read_text(encoding="utf-8"), LOG.read_text(encoding="utf-8"), version,
                                   os.environ.get("RELEASE_DATE", ""), url)
        if action == "preflight":
            preflight(ids, version, sha)
        else:
            PROPS.write_text(props, encoding="utf-8")
            LOG.write_text(log, encoding="utf-8")
            links = [f"- [{p}](https://www.nuget.org/packages/{p}/{version})" for p in ids]
            Path("release-notes.md").write_text(
                f"{notes}\n\nSource commit: {sha}\n\n<details><summary>{len(ids)} NuGet packages</summary>\n\n"
                + "\n".join(links) + "\n</details>\n", encoding="utf-8")
    else:
        raise ValueError(action)
    print(f"{action}: {len(ids)} packages at {version} ({sha})")


if __name__ == "__main__":
    main()
