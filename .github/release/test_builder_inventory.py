import csv
import io
import json
import unittest

from verify_builder_inventory import COLUMNS, PENDING, REVIEW, check, project_facts, read_rows


class BuilderInventoryTests(unittest.TestCase):
    def setUp(self):
        self.alpha = "src/Alpha/A/A.csproj"
        self.beta = "src/Beta/B/B.csproj"
        self.solution = f'<Solution><Project Path="{self.alpha}"/><Project Path="{self.beta}"/></Solution>'
        self.release_filter = json.dumps({"solution": {
            "path": "Wiaoj.Libs.slnx", "projects": [self.alpha.replace("/", "\\")],
        }})
        self.tracked = {self.alpha, self.beta, "src/Alpha/A/AbcBuilderExtensions.Registration.cs"}
        self.xml = {
            self.alpha: '<Project><ItemGroup><ProjectReference Include="../../Beta/B/B.csproj" />'
                        '<PackageReference Include="Test.Package" /></ItemGroup></Project>',
            self.beta: '<Project><PropertyGroup><IsPackable>false</IsPackable></PropertyGroup></Project>',
        }

    def facts(self):
        return project_facts(self.tracked, self.solution, self.release_filter, self.beta, self.xml.__getitem__)

    def test_candidate_and_release_facts_are_separate(self):
        alpha, beta = self.facts()
        self.assertEqual(alpha["Release filter"], "Included")
        self.assertEqual(alpha["Direct declared dependencies"], "B; package:Test.Package")
        self.assertEqual(alpha["Candidate registration files"], "AbcBuilderExtensions.Registration.cs")
        self.assertEqual(beta["Release filter"], "Excluded")
        self.assertEqual(beta["Packing shape"], "Non-packable tooling/test support")

    def test_rejects_missing_stale_and_extra_rows(self):
        facts = self.facts()
        rows = {row["Project"]: row.copy() for row in facts}
        check(facts, rows)
        rows.pop(self.beta)
        rows[self.alpha]["Candidate registration files"] = "-"
        rows["src/Removed/R.csproj"] = {}
        with self.assertRaisesRegex(ValueError, "missing=.*stale facts=.*extra="):
            check(facts, rows)

    def test_rejects_duplicate_and_incomplete_rows_but_allows_explicit_review_debt(self):
        row = self.facts()[0] | {field: PENDING for field in REVIEW}
        stream = io.StringIO(newline="")
        writer = csv.DictWriter(stream, COLUMNS, delimiter="\t")
        writer.writeheader()
        writer.writerow(row)
        self.assertEqual(read_rows(io.StringIO(stream.getvalue())), {self.alpha: row})
        writer.writerow(row)
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            read_rows(io.StringIO(stream.getvalue()))

        row["Role"] = ""
        incomplete = io.StringIO(newline="")
        writer = csv.DictWriter(incomplete, COLUMNS, delimiter="\t")
        writer.writeheader()
        writer.writerow(row)
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            read_rows(io.StringIO(incomplete.getvalue()))

    def test_rejects_a_tracked_project_missing_from_existing_release_scope(self):
        self.tracked.add("src/New/Unclassified.csproj")
        with self.assertRaisesRegex(ValueError, "Unclassified source projects"):
            self.facts()


if __name__ == "__main__":
    unittest.main()
