namespace Fixture.Fail;

// The implementation must be internal sealed under DependencyInjection.
public class WidgetBuilder : Fixture.Fail.DependencyInjection.IWidgetBuilder {
    public int Count => 0;
}
