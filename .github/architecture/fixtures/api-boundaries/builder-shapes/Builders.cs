namespace Fixture.Shapes;

public partial interface IPartialBuilder {
    int Count { get; }
}

public class Base<T> { }

// A generic argument in a base type is not a builder implementation.
public class DerivedBuilder : Base<IPartialBuilder> {
    public int Count => 0;
}

// A generic constraint is not a builder implementation either.
public class Constrained<T> where T : IPartialBuilder { }

internal interface IHiddenBuilder {
    int Count { get; }
}
