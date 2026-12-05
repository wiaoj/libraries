using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

if(RuntimeFeature.IsDynamicCodeSupported) {
    throw new InvalidOperationException("This fixture must execute as the published Native AOT binary.");
}

ServiceCollection services = new();
services.AddSingleton<ISingletonProbe, SingletonProbe>();
services.AddScoped<IScopedProbe, ScopedProbe>();
services.AddTransient<ITransientProbe, TransientProbe>();
VerifyLifetimes.Run(services);
Console.WriteLine("Native AOT explicit registration/lifetimes verified.");
