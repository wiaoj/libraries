using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Fixture.Pass.Tests.Unit")]
[assembly: InternalsVisibleTo("Wiaoj.Benchmarks.Fixture")]
[assembly: InternalsVisibleTo("DynamicProxyGenAssembly2")]

namespace Fixture.Pass;

public interface IWidgetBuilder {
    int Count { get; }
}
