using System.Numerics;

namespace Wiaoj.Preconditions.Tests.Unit;

public sealed class NumericRangeTests {
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Unordered_value_or_bound_is_rejected_by_all_overloads(int position) {
        CheckUnordered<Half>(position);
        CheckUnordered<float>(position);
        CheckUnordered<double>(position);
    }

    private static void CheckUnordered<T>(int position) where T : IFloatingPointIeee754<T> {
        T value = position == 0 ? T.NaN : T.One;
        T minimum = position == 1 ? T.NaN : T.Zero;
        T maximum = position == 2 ? T.NaN : T.One + T.One;
        AssertRejected(value, minimum, maximum);
    }

    [Fact]
    public void Reversed_bounds_and_incomparable_custom_values_are_rejected() {
        AssertRejected(2, 3, 1);
        AssertRejected(new PartialOrder(1, 2), new PartialOrder(0, 1), new PartialOrder(2, 1));
        Preca.ThrowIfOutOfRange(new PartialOrder(1, 1), new PartialOrder(0, 1), new PartialOrder(2, 1));
    }

    [Fact]
    public void Ordered_endpoints_including_infinities_keep_their_boundary_semantics() {
        Preca.ThrowIfOutOfRange(1, 1, 2);
        Preca.ThrowIfOutOfRange(2, 1, 2);
        Preca.ThrowIfOutOfRange(1, 1, 1);
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => Preca.ThrowIfNotBetweenExclusive(1, 1, 1));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => Preca.ThrowIfNotBetweenExclusive(2, 1, 2));
        Preca.ThrowIfNotBetweenExclusive(2, 1, 3);
        Preca.ThrowIfOutOfRange(double.NegativeInfinity, double.NegativeInfinity, double.PositiveInfinity);
        Preca.ThrowIfOutOfRange(double.PositiveInfinity, double.NegativeInfinity, double.PositiveInfinity);
        Preca.ThrowIfNotBetweenExclusive(0d, double.NegativeInfinity, double.PositiveInfinity);
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            Preca.ThrowIfNotBetweenExclusive(double.NegativeInfinity, double.NegativeInfinity, double.PositiveInfinity));
    }

    private static void AssertRejected<T>(T value, T minimum, T maximum) where T : IComparisonOperators<T, T, bool> {
        Assert.Equal(nameof(value), Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            Preca.ThrowIfOutOfRange(value, minimum, maximum)).ParamName);
        Assert.Equal(nameof(value), Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            Preca.ThrowIfNotBetweenExclusive(value, minimum, maximum)).ParamName);

        var expected = new RangeException();
        Assert.Same(expected, Assert.Throws<RangeException>(() =>
            Preca.ThrowIfOutOfRange(value, minimum, maximum, () => expected)));
        Assert.Same(expected, Assert.Throws<RangeException>(() =>
            Preca.ThrowIfNotBetweenExclusive(value, minimum, maximum, () => expected)));
        Assert.Same(expected, Assert.Throws<RangeException>(() =>
            Preca.ThrowIfOutOfRange(value, minimum, maximum, expected, static ex => ex)));
        Assert.Same(expected, Assert.Throws<RangeException>(() =>
            Preca.ThrowIfNotBetweenExclusive(value, minimum, maximum, expected, static ex => ex)));
        Assert.Throws<RangeException>(() => Preca.ThrowIfOutOfRange<T, RangeException>(value, minimum, maximum));
        Assert.Throws<RangeException>(() => Preca.ThrowIfNotBetweenExclusive<T, RangeException>(value, minimum, maximum));
    }

    private sealed class RangeException : Exception {
        public RangeException() { }
    }

    private readonly record struct PartialOrder(int Value, int Group) : IComparisonOperators<PartialOrder, PartialOrder, bool> {
        public static bool operator <(PartialOrder left, PartialOrder right) => left.Group == right.Group && left.Value < right.Value;
        public static bool operator >(PartialOrder left, PartialOrder right) => right < left;
        public static bool operator <=(PartialOrder left, PartialOrder right) => left < right || left == right;
        public static bool operator >=(PartialOrder left, PartialOrder right) => right <= left;
    }
}
