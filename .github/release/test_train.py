"""Offline checks. No credentials, network or publishing."""
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
from zipfile import ZipFile

import train


class ReleaseTests(unittest.TestCase):
    def test_inventory(self):
        ids = train.packages()
        self.assertIn("wiaoj.identifiers", ids)
        self.assertNotIn("wiaoj.identifiers.generators", ids)

    def test_repository_snapshot(self):
        props = train.PROPS.read_text(encoding="utf-8")
        log = train.LOG.read_text(encoding="utf-8")
        old = train.ET.fromstring(props).findtext(".//Version")
        next_version = f"{int(old.split('.')[0]) + 1}.0.0"
        updated, history, _ = train.update(props, log, next_version, "2026-12-17", "url")
        self.assertIn(f"<Version>{next_version}</Version>", updated)
        self.assertIn(f"## {next_version} ", history)

    def test_versions(self):
        train.check_version("1.0.0-rc.10", "1.0.0-rc.2", [])
        train.check_version("1.0.0", "1.0.0-rc.10", [])
        for version in ("0.9.9", "1.0.0-alpha", "1.0.0+meta", "1.0.0-rc.2"):
            with self.assertRaises(ValueError):
                train.check_version(version, "1.0.0-alpha", ["1.0.0-rc.3"])

    def test_existing_packages(self):
        baseline = train.ET.parse(train.PROPS).findtext(".//Version")
        major = int(baseline.split(".")[0]) + 1
        version = f"{major}.0.0"
        ids = ["wiaoj.primitives"]
        with patch.object(train, "read_feed") as feed:
            feed.return_value = train.json.dumps({"versions": [baseline, version]})
            with patch.object(train, "published", return_value=True) as check:
                train.preflight(ids, version, "source")
                check.assert_called_once_with(ids[0], version, "source")
            feed.return_value = train.json.dumps({"versions": [baseline, f"{major}.0.0-beta"]})
            with self.assertRaisesRegex(ValueError, "previous release"):
                train.preflight(ids, version, "source")

    def test_pack_must_match(self):
        spec = ('<package xmlns="urn:nuget"><metadata><id>Wiaoj.Test</id>'
                '<version>1.0.0</version><repository commit="abc"/></metadata></package>')
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            with ZipFile(root / "a.nupkg", "w") as archive:
                archive.writestr("a.nuspec", spec)
            ids = ["wiaoj.test"]
            train.check_pack(ids, "1.0.0", "abc", root)
            for names, version, sha in [(ids, "1.0.1", "abc"), (ids, "1.0.0", "other"),
                                        (ids + ["wiaoj.missing"], "1.0.0", "abc")]:
                with self.assertRaises(ValueError):
                    train.check_pack(names, version, sha, root)

    def test_partial_publish(self):
        with patch.object(train, "published", return_value=False):
            with self.assertRaisesRegex(ValueError, "Missing from NuGet"):
                train.confirm(["a"], "1.0.0", "abc", attempts=1)
        with patch.object(train, "published", side_effect=[False, True]), patch("train.time.sleep"):
            train.confirm(["a"], "1.0.0", "abc", attempts=2)

    def test_unreleased_only(self):
        props = "<Project><Version>1.0.0</Version><Baseline>0.1</Baseline></Project>"
        for note in ("", "### Breaking changes\n\n- Upgrade"):
            log = f"# History\n\n## Unreleased\n\n{note}\n\n## 1.0.0\n\nPrevious\n"
            updated, history, notes = train.update(props, log, "1.0.1", "2026-12-17", "url")
            self.assertEqual(updated, props.replace("1.0.0", "1.0.1"))
            self.assertEqual(notes, note)
            self.assertIn("## Unreleased\n\n## 1.0.1 — published 2026-12-17", history)
            self.assertTrue(history.endswith("## 1.0.0\n\nPrevious\n"))
            with self.assertRaises(ValueError):
                train.update(updated, history, "1.0.1", "2026-12-17", "url")

    def test_tag_collision(self):
        with patch.object(train, "git", return_value="abc\trefs/tags/v1.0.0"):
            train.check_tag("v1.0.0", "abc")
            with self.assertRaisesRegex(ValueError, "another commit"):
                train.check_tag("v1.0.0", "def")


if __name__ == "__main__":
    unittest.main()
