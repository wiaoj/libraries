using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Extensions.DependencyInjection;

ServiceCollection services = new();
services.Scan(scan => scan.FromAssemblyOf<SingletonProbe>()
    .AddClasses(type => type == typeof(SingletonProbe))
    .AsSelf());
