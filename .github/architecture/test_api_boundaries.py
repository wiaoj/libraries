import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from check_api_boundaries import compare, is_test_tooling, parse_allowlist, scan

FIXTURES = Path(__file__).resolve().parent / 'fixtures' / 'api-boundaries'


class ApiBoundaryCheckTests(unittest.TestCase):
    def test_conforming_fixture_is_clean(self):
        self.assertEqual([], scan(FIXTURES / 'pass'))

    def test_internal_namespace_exports_are_reported(self):
        entries = [entry for entry in scan(FIXTURES / 'fail') if entry.startswith('internal-namespace\t')]

        self.assertEqual(
            ['internal-namespace\tInternal/BlockLeaked.cs\tFixture.Fail.Internal.Block\tBlockLeaked',
             'internal-namespace\tInternal/Leaked.cs\tFixture.Fail.Internal\tLeaked',
             'internal-namespace\tInternal/Leaked.cs\tFixture.Fail.Internal\tNested'],
            entries)
        # A public type nested in an internal type is not exported.
        self.assertNotIn('Hidden', '\n'.join(entries))

    def test_block_comments_do_not_create_types_namespaces_or_friends(self):
        entries = scan(FIXTURES / 'fail')

        joined = '\n'.join(entries)
        self.assertNotIn('Ghost', joined)
        self.assertNotIn('CommentedFriend', joined)
        self.assertNotIn('Fixture.Fail.Internal.Commented', joined)

    def test_builder_interface_must_live_in_the_package_root(self):
        entries = [entry for entry in scan(FIXTURES / 'fail') if entry.startswith('builder-interface-')]

        self.assertEqual(
            ['builder-interface-namespace\tDependencyInjection/IWidgetBuilder.cs\tIWidgetBuilder\t'
             'Fixture.Fail.DependencyInjection\tFixture.Fail'],
            entries)

    def test_builder_implementation_must_be_internal_sealed_under_dependency_injection(self):
        entries = [entry for entry in scan(FIXTURES / 'fail') if entry.startswith('builder-implementation-')]

        self.assertIn('builder-implementation-visibility\tWidgetBuilder.cs\tWidgetBuilder\tpublic', entries)
        self.assertIn('builder-implementation-namespace\tWidgetBuilder.cs\tWidgetBuilder\t'
                      'Fixture.Fail\tFixture.Fail.DependencyInjection', entries)

    def test_generic_arguments_and_constraints_are_not_builder_implementations(self):
        entries = [entry for entry in scan(FIXTURES / 'builder-shapes')
                   if entry.startswith('builder-implementation-')]

        self.assertEqual([], entries)

    def test_partial_public_interface_is_accepted_and_hidden_interface_is_reported(self):
        entries = [entry for entry in scan(FIXTURES / 'builder-shapes')
                   if entry.startswith('builder-interface-')]

        self.assertEqual(
            ['builder-interface-visibility\tBuilders.cs\tIHiddenBuilder\tFixture.Shapes\tinternal'],
            entries)

    def test_production_internals_visible_to_is_reported(self):
        entries = [entry for entry in scan(FIXTURES / 'fail') if entry.startswith('internals-visible-to\t')]

        self.assertEqual(['internals-visible-to\tInternal/Leaked.cs\tFixture.Fail.ProductionFriend'], entries)

    def test_test_benchmark_and_proxy_friends_are_allowed(self):
        self.assertTrue(is_test_tooling('Wiaoj.Webhooks.Tests.Unit'))
        self.assertTrue(is_test_tooling('Wiaoj.Benchmarks.Http'))
        self.assertTrue(is_test_tooling('DynamicProxyGenAssembly2'))
        self.assertFalse(is_test_tooling('Wiaoj.Webhooks'))

    def test_new_and_stale_baseline_entries_are_distinguished(self):
        new, stale = compare({'b', 'a'}, {'a', 'c'})

        self.assertEqual(['b'], new)
        self.assertEqual(['c'], stale)

    def test_allowlist_entries_require_an_owner_and_rationale(self):
        entries, problems = parse_allowlist(
            'Wiaoj.Reviewed  # owner: narrow reason\n'
            'Wiaoj.Unreviewed\n'
            'Wiaoj.Empty  #\n')

        self.assertEqual({'Wiaoj.Reviewed'}, entries)
        self.assertEqual(2, len(problems))


if __name__ == '__main__':
    unittest.main()
