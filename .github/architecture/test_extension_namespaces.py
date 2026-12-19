import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from check_extension_namespaces import compare, scan

FIXTURES = Path(__file__).resolve().parent / 'fixtures'


class ExtensionNamespaceCheckTests(unittest.TestCase):
    def test_extension_in_receiver_namespace_passes(self):
        violations, unresolved = scan(FIXTURES / 'pass')

        self.assertEqual([], violations)
        self.assertEqual([], unresolved)

    def test_extension_in_another_namespace_is_reported(self):
        violations, _ = scan(FIXTURES / 'fail')

        self.assertEqual(1, len(violations), violations)
        _, receiver, declared, expected = violations[0]
        self.assertEqual('IWidget', receiver)
        self.assertEqual('Fixture.Fail.Extensions', declared)
        self.assertEqual('Fixture.Fail', expected)

    def test_new_and_stale_baseline_entries_are_distinguished(self):
        new, stale = compare({'b', 'a'}, {'a', 'c'})

        self.assertEqual(['b'], new)
        self.assertEqual(['c'], stale)


if __name__ == '__main__':
    unittest.main()
