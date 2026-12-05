using Microsoft.Extensions.DependencyInjection;

public interface ISingletonProbe;
public interface IScopedProbe { ISingletonProbe Dependency { get; } }
public interface ITransientProbe { IScopedProbe Dependency { get; } }

public sealed class SingletonProbe : ISingletonProbe;
public sealed class ScopedProbe(ISingletonProbe dependency) : IScopedProbe {
    public ISingletonProbe Dependency => dependency;
}
public sealed class TransientProbe(IScopedProbe dependency) : ITransientProbe {
    public IScopedProbe Dependency => dependency;
}

internal static class VerifyLifetimes {
    internal static void Run(IServiceCollection services) {
        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
        using IServiceScope first = provider.CreateScope();
        using IServiceScope second = provider.CreateScope();
        ISingletonProbe singleton = provider.GetRequiredService<ISingletonProbe>();
        IScopedProbe firstScoped = first.ServiceProvider.GetRequiredService<IScopedProbe>();
        IScopedProbe secondScoped = second.ServiceProvider.GetRequiredService<IScopedProbe>();
        ITransientProbe firstTransient = first.ServiceProvider.GetRequiredService<ITransientProbe>();
        ITransientProbe again = first.ServiceProvider.GetRequiredService<ITransientProbe>();
        ITransientProbe secondTransient = second.ServiceProvider.GetRequiredService<ITransientProbe>();

        Check(singleton is SingletonProbe && firstScoped is ScopedProbe && firstTransient is TransientProbe);
        Check(ReferenceEquals(singleton, first.ServiceProvider.GetRequiredService<ISingletonProbe>()));
        Check(ReferenceEquals(singleton, second.ServiceProvider.GetRequiredService<ISingletonProbe>()));
        Check(ReferenceEquals(firstScoped, first.ServiceProvider.GetRequiredService<IScopedProbe>()));
        Check(!ReferenceEquals(firstScoped, secondScoped));
        Check(ReferenceEquals(singleton, firstScoped.Dependency) && ReferenceEquals(singleton, secondScoped.Dependency));
        Check(!ReferenceEquals(firstTransient, again) && !ReferenceEquals(firstTransient, secondTransient));
        Check(ReferenceEquals(firstScoped, firstTransient.Dependency) && ReferenceEquals(firstScoped, again.Dependency));
        Check(ReferenceEquals(secondScoped, secondTransient.Dependency));
    }

    private static void Check(bool condition) {
        if(!condition) throw new InvalidOperationException("DI composition did not preserve a service or lifetime.");
    }
}
