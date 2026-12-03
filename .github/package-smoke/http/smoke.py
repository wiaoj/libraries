"""Restore and run a standalone consumer against the just-packed release candidates."""

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile


PAGINATION_PACKAGES = (
    "Wiaoj.Preconditions",
    "Wiaoj.Primitives",
    "Wiaoj.Pagination",
    "Wiaoj.Pagination.AspNetCore",
)


def version_for(feed: Path, package: str) -> str:
    matches = []
    for path in feed.glob(f"{package}.*.nupkg"):
        with zipfile.ZipFile(path) as archive:
            if f"{package}.nuspec" not in archive.namelist():
                continue  # The filename glob also matches IDs such as Wiaoj.Http.AspNetCore.
            with archive.open(f"{package}.nuspec") as nuspec:
                root = ET.parse(nuspec).getroot()
                matches.append(root.findtext("./{*}metadata/{*}version"))
    if len(matches) != 1 or not matches[0]:
        raise ValueError(f"Expected exactly one packed candidate for {package}, found {matches}")
    return matches[0]


def check_consumer(feed: Path, entry_package: str, packages: tuple[str, ...], program: str) -> None:
    versions = {package: version_for(feed, package) for package in packages}
    with tempfile.TemporaryDirectory(prefix="wiaoj-http-smoke-") as path:
        root = Path(path)
        source = Path(__file__).resolve().parent
        shutil.copyfile(source / "HttpPackageSmoke.csproj.in", root / "HttpPackageSmoke.csproj")
        shutil.copyfile(source / program, root / "Program.cs")

        config = ET.Element("configuration")
        sources = ET.SubElement(config, "packageSources")
        ET.SubElement(sources, "clear")
        ET.SubElement(sources, "add", key="candidate", value=str(feed))
        ET.SubElement(sources, "add", key="nuget.org", value="https://api.nuget.org/v3/index.json")
        mapping = ET.SubElement(config, "packageSourceMapping")
        candidates = ET.SubElement(mapping, "packageSource", key="candidate")
        for package in packages:
            ET.SubElement(candidates, "package", pattern=package)
        public = ET.SubElement(mapping, "packageSource", key="nuget.org")
        ET.SubElement(public, "package", pattern="*")
        config_path = root / "NuGet.Config"
        ET.ElementTree(config).write(config_path, encoding="utf-8", xml_declaration=True)

        environment = {
            **os.environ,
            "SmokePackageId": entry_package,
            "SmokePackageVersion": versions[entry_package],
        }
        subprocess.run(["dotnet", "restore", "HttpPackageSmoke.csproj", "--configfile", str(config_path),
                        "--packages", str(root / "packages"), "--disable-build-servers", "-m:1"],
                       cwd=root, env=environment, check=True)

        assets = json.loads((root / "obj" / "project.assets.json").read_text(encoding="utf-8"))
        framework = "net11.0"
        target = assets["targets"][framework]
        if any(key.split("/")[0] in {"Wiaoj.Http", "Wiaoj.Http.AspNetCore"} for key in target):
            raise ValueError(f"{framework} restored an unpublished HTTP dependency")
        for package, packed_version in versions.items():
            resolved = target.get(f"{package}/{packed_version}", {})
            if resolved.get("type") != "package":
                raise ValueError(f"{framework} did not restore {package}/{packed_version} as a package")
        subprocess.run(["dotnet", "build", "HttpPackageSmoke.csproj", "--no-restore",
                        "-c", "Release", "-f", framework, "--disable-build-servers", "-m:1"],
                       cwd=root, env=environment, check=True)
        subprocess.run(["dotnet", str(root / "bin" / "Release" / framework / "HttpPackageSmoke.dll")],
                       cwd=root, check=True)

        # The same exact candidate must not accidentally advertise a .NET 10 asset.
        incompatible = subprocess.run(
            ["dotnet", "restore", "HttpPackageSmoke.csproj", "--configfile", str(config_path),
             "--packages", str(root / "packages"), "-p:TargetFramework=net10.0",
             "--disable-build-servers", "-m:1"],
            cwd=root, env=environment, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
        )
        if incompatible.returncode == 0 or not any(
            "NU1202" in line and entry_package in line for line in incompatible.stdout.splitlines()
        ):
            raise ValueError(f"Expected NU1202 for {entry_package} on net10.0:\n{incompatible.stdout}")
        print(f"net10.0 rejected {entry_package} as expected (NU1202)")


if __name__ == "__main__":
    feed = Path(sys.argv[1]).resolve(strict=True)
    for archive in feed.glob("Wiaoj.Http.*.nupkg"):
        raise ValueError(f"Unexpected unpublished HTTP package: {archive.name}")
    check_consumer(feed, "Wiaoj.Pagination.AspNetCore", PAGINATION_PACKAGES, "PaginationConsumer.cs")
