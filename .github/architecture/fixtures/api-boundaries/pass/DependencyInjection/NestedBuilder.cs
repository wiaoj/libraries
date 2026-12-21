namespace Fixture.Pass.DependencyInjection;

internal sealed class WidgetBuilder : Fixture.Pass.IWidgetBuilder {
    public int Count => 0;
}

internal sealed class NestedBuilder : Fixture.Pass.IWidgetBuilder {
    public int Count => 0;
}
