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

    def test_namespace_is_resolved_per_member_not_per_file(self):
        violations, unresolved = scan(FIXTURES / 'per-member')

        self.assertEqual([], unresolved)
        self.assertEqual(
            [('Extensions/MixedExtensions.cs', 'Fixture.Contracts.IUnique',
              'Fixture.Other', 'Fixture.Contracts'),
             ('Extensions/MixedExtensions.cs', 'Fixture.Contracts.IWidget',
              'Fixture.Other', 'Fixture.Contracts')],
            violations)

    def test_alias_global_and_ref_receivers_are_resolved(self):
        violations, _ = scan(FIXTURES / 'per-member')

        receivers = {violation[1] for violation in violations}
        # The alias and the global:: receiver in the correct namespace are not reported.
        self.assertNotIn('IWidget', receivers)
        self.assertNotIn('IUnique', receivers)

    def test_array_pointer_and_tuple_receivers_are_not_silently_skipped(self):
        _, unresolved = scan(FIXTURES / 'receiver-shapes')

        joined = '\n'.join(unresolved)
        self.assertIn('cannot resolve receiver shape IWidget[]', joined)
        self.assertIn('cannot resolve receiver shape IWidget*', joined)
        self.assertIn('cannot parse receiver', joined)
        # A nullable annotation is normalized, not treated as an unsupported shape.
        self.assertNotIn('IWidget?', joined)


if __name__ == '__main__':
    unittest.main()
