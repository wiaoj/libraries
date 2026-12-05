using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Extensions.DependencyInjection;

if(!RuntimeFeature.IsDynamicCodeSupported) {
    throw new InvalidOperationException("This fixture must execute on the ordinary JIT runtime.");
}

ServiceCollection services = new();
services.Scan(scan => scan.FromAssemblyOf<SingletonProbe>()
    .AddClasses(type => typeof(ISingletonProbe).IsAssignableFrom(type))
    .AsImplementedInterfaces().WithSingletonLifetime());
services.Scan(scan => scan.FromAssemblyOf<ScopedProbe>()
    .AddClasses(type => typeof(IScopedProbe).IsAssignableFrom(type))
    .AsImplementedInterfaces().WithScopedLifetime());
services.Scan(scan => scan.FromAssemblyOf<TransientProbe>()
    .AddClasses(type => typeof(ITransientProbe).IsAssignableFrom(type))
    .AsImplementedInterfaces().WithTransientLifetime());
VerifyLifetimes.Run(services);
Console.WriteLine("Ordinary JIT scanning/lifetimes verified.");
