using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Wiaoj.Mediator.Internal;

internal enum BehaviorCategory {
    All,
    Command,
    Query,
    Stream
}

internal sealed record BehaviorRegistryItem(Type Type, BehaviorCategory Category, ServiceLifetime Lifetime);

internal sealed class MediatorBuilder(IServiceCollection services) : IMediatorBuilder {
    // Descriptors this builder owns. They are removed and re-derived on every configuration
    // change, so calls made after AddMediator returned still take effect.
    private readonly List<ServiceDescriptor> ownedDescriptors = [];

    public IServiceCollection Services { get; } = services;

    public List<Type> AssemblyMarkers { get; } = [];
    public List<Type> ManualHandlers { get; } = [];
    public List<Type> ManualPreProcessors { get; } = [];
    public List<Type> ManualPostProcessors { get; } = [];
    public List<BehaviorRegistryItem> Behaviors { get; } = [];

    public ServiceLifetime DefaultLifetime { get; private set; } = ServiceLifetime.Scoped;
    public bool IsTracingEnabled { get; private set; } = false;

    // ── Lifetime / Diagnostics ──────────────────────────────────────────────

    public IMediatorBuilder WithDefaultLifetime(ServiceLifetime lifetime) {
        this.DefaultLifetime = lifetime;
        this.Synchronize();
        return this;
    }

    public IMediatorBuilder WithOpenTelemetry() {
        this.IsTracingEnabled = true;
        return this;
    }

    // ── Handler Registration ────────────────────────────────────────────────

    public IMediatorBuilder RegisterHandlersFromAssemblyContaining<TMarker>() {
        this.AssemblyMarkers.Add(typeof(TMarker));
        this.Synchronize();
        return this;
    }

    public IMediatorBuilder RegisterHandler<THandler>() {
        this.ManualHandlers.Add(typeof(THandler));
        this.Synchronize();
        return this;
    }

    // ── Processor Registration ──────────────────────────────────────────────

    public IMediatorBuilder RegisterPreProcessor<TPreProcessor>() {
        this.ManualPreProcessors.Add(typeof(TPreProcessor));
        this.Synchronize();
        return this;
    }

    public IMediatorBuilder RegisterPostProcessor<TPostProcessor>() {
        this.ManualPostProcessors.Add(typeof(TPostProcessor));
        this.Synchronize();
        return this;
    }

    // ── Behavior Registration ───────────────────────────────────────────────

    public IMediatorBuilder AddOpenBehavior(Type behaviorType, ServiceLifetime lifetime = ServiceLifetime.Scoped) {
        this.Behaviors.Add(new BehaviorRegistryItem(behaviorType, BehaviorCategory.All, lifetime));
        this.Synchronize();
        return this;
    }

    public IMediatorBuilder AddOpenBehavior<TBehavior>(ServiceLifetime lifetime = ServiceLifetime.Scoped) {
        return AddOpenBehavior(typeof(TBehavior), lifetime);
    }

    public IMediatorBuilder AddCommandBehavior(Type behaviorType, ServiceLifetime lifetime = ServiceLifetime.Scoped) {
        this.Behaviors.Add(new BehaviorRegistryItem(behaviorType, BehaviorCategory.Command, lifetime));
        this.Synchronize();
        return this;
    }

    public IMediatorBuilder AddCommandBehavior<TBehavior>(ServiceLifetime lifetime = ServiceLifetime.Scoped) {
        return AddCommandBehavior(typeof(TBehavior), lifetime);
    }

    public IMediatorBuilder AddQueryBehavior(Type behaviorType, ServiceLifetime lifetime = ServiceLifetime.Scoped) {
        this.Behaviors.Add(new BehaviorRegistryItem(behaviorType, BehaviorCategory.Query, lifetime));
        this.Synchronize();
        return this;
    }

    public IMediatorBuilder AddQueryBehavior<TBehavior>(ServiceLifetime lifetime = ServiceLifetime.Scoped) {
        return AddQueryBehavior(typeof(TBehavior), lifetime);
    }

    public IMediatorBuilder AddStreamBehavior(Type behaviorType, ServiceLifetime lifetime = ServiceLifetime.Scoped) {
        this.Behaviors.Add(new BehaviorRegistryItem(behaviorType, BehaviorCategory.Stream, lifetime));
        this.Synchronize();
        return this;
    }

    public IMediatorBuilder AddStreamBehavior<TBehavior>(ServiceLifetime lifetime = ServiceLifetime.Scoped) {
        return AddStreamBehavior(typeof(TBehavior), lifetime);
    }

    // ── Introspection ────────────────────────────────────────────────────────

    public bool HasBehavior(Type behaviorType) {
        return this.Behaviors.Any(b => b.Type == behaviorType);
    }

    public bool HasHandler(Type handlerType) {
        return this.ManualHandlers.Contains(handlerType)
                                                     || this.AssemblyMarkers.Any(m => m.Assembly == handlerType.Assembly);
    }

    public bool HasPreProcessor(Type processorType) {
        return this.ManualPreProcessors.Contains(processorType)
                                                            || this.AssemblyMarkers.Any(m => m.Assembly == processorType.Assembly);
    }

    public bool HasPostProcessor(Type processorType) {
        return this.ManualPostProcessors.Contains(processorType)
                                                             || this.AssemblyMarkers.Any(m => m.Assembly == processorType.Assembly);
    }

    // ── Registration ────────────────────────────────────────────────────────

    /// <summary>
    /// Adds a descriptor only when the collection has no descriptor for its service type,
    /// remembering the ones added here so a later configuration change can replace them.
    /// </summary>
    internal void AddOwned(ServiceDescriptor descriptor) {
        int count = this.Services.Count;
        this.Services.TryAdd(descriptor);
        if(this.Services.Count > count)
            this.ownedDescriptors.Add(descriptor);
    }

    /// <summary>
    /// Re-derives every registration from the current configuration. Called after each
    /// builder call so configuration made after <c>AddMediator</c> returned is not ignored.
    /// </summary>
    internal void Synchronize() {
        foreach(ServiceDescriptor descriptor in this.ownedDescriptors) {
            for(int i = this.Services.Count - 1; i >= 0; i--) {
                if(ReferenceEquals(this.Services[i], descriptor)) {
                    this.Services.RemoveAt(i);
                    break;
                }
            }
        }

        this.ownedDescriptors.Clear();
        MediatorRegistration.Apply(this);
    }
}
