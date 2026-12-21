import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from check_api_boundaries import compare, is_test_tooling, scan

FIXTURES = Path(__file__).resolve().parent / 'fixtures' / 'api-boundaries'


class ApiBoundaryCheckTests(unittest.TestCase):
    def test_conforming_fixture_is_clean(self):
        self.assertEqual([], scan(FIXTURES / 'pass'))

    def test_internal_namespace_exports_are_reported(self):
        entries = [entry for entry in scan(FIXTURES / 'fail') if entry.startswith('internal-namespace\t')]

        self.assertEqual(
            ['internal-namespace\tInternal/Leaked.cs\tFixture.Fail.Internal\tLeaked',
             'internal-namespace\tInternal/Leaked.cs\tFixture.Fail.Internal\tNested',
             'internal-namespace\tInternal/Leaked.cs\tFixture.Fail.Internal.Block\tBlockLeaked'],
            entries)
        # A public type nested in an internal type is not exported.
        self.assertNotIn('Hidden', '\n'.join(entries))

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


if __name__ == '__main__':
    unittest.main()
