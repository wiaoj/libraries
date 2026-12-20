using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using Wiaoj.Mediator.Behaviors;

namespace Wiaoj.Mediator.Internal;

/// <summary>
/// Turns the current <see cref="MediatorBuilder"/> configuration into service descriptors
/// and into the frozen handler registry. Both are derived lazily so that builder calls made
/// after <c>AddMediator</c> returned are still observed.
/// </summary>
internal static class MediatorRegistration {

    // ─────────────────────────────────────────────────────────────────────────
    // Service registrations
    // ─────────────────────────────────────────────────────────────────────────

    public static void Apply(MediatorBuilder builder) {
        List<Type> allTypes = CollectTypes(builder);

        foreach(ExceptionHandlerDescriptor eh in FindExceptionHandlers(allTypes))
            builder.AddOwned(ServiceDescriptor.Scoped(eh.Interface, eh.Implementation));

        foreach(ProcessorDescriptor pd in FindPreProcessors(allTypes))
            builder.AddOwned(new ServiceDescriptor(pd.Implementation, pd.Implementation, builder.DefaultLifetime));

        foreach(ProcessorDescriptor pd in FindPostProcessors(allTypes))
            builder.AddOwned(new ServiceDescriptor(pd.Implementation, pd.Implementation, builder.DefaultLifetime));

        foreach(HandlerDescriptor h in FindHandlers(allTypes)) {
            builder.AddOwned(new ServiceDescriptor(h.Implementation, h.Implementation, builder.DefaultLifetime));

            foreach(BehaviorRegistration behavior in FindBehaviors(builder, h))
                builder.AddOwned(new ServiceDescriptor(behavior.Type, behavior.Type, behavior.Lifetime));
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Handler registry (compiled pipelines)
    // ─────────────────────────────────────────────────────────────────────────

    public static HandlerRegistry BuildRegistry(MediatorBuilder builder) {
        List<Type> allTypes = CollectTypes(builder);

        List<HandlerDescriptor> handlerDescriptors = FindHandlers(allTypes);
        List<ExceptionHandlerDescriptor> exceptionHandlers = FindExceptionHandlers(allTypes);
        List<ProcessorDescriptor> preProcessorDescs = FindPreProcessors(allTypes);
        List<ProcessorDescriptor> postProcessorDescs = FindPostProcessors(allTypes);

        HandlerRegistry registry = new();

        foreach(HandlerDescriptor h in handlerDescriptors) {
            if(h.IsStream) {
                object compiled = PipelineCompiler.CompileStreamHandler(h.RequestType, h.ResponseType, h.Implementation);
                registry.RegisterStream(h.RequestType, compiled);
                continue;
            }

            List<Type> validBehaviors = [.. FindBehaviors(builder, h).Select(b => b.Type)];

            object pipeline = PipelineCompiler.CompileRequestHandler(
                h.RequestType, h.ResponseType, h.Implementation, validBehaviors);

            Type exceptionHandlerInterface = typeof(IRequestExceptionHandler<,,>)
                .MakeGenericType(h.RequestType, h.ResponseType, typeof(Exception));

            bool hasExceptionHandler = exceptionHandlers
                .Any(x => exceptionHandlerInterface.IsAssignableFrom(x.Interface));

            if(hasExceptionHandler) {
                pipeline = PipelineWrappers.WrapWithExceptionHandler(
                    pipeline, h.RequestType, h.ResponseType, exceptionHandlerInterface);
            }

            List<Type> matchedPre = MatchProcessors(preProcessorDescs, h.RequestType, h.ResponseType);
            List<Type> matchedPost = MatchProcessors(postProcessorDescs, h.RequestType, h.ResponseType);

            if(matchedPre.Count > 0 || matchedPost.Count > 0) {
                pipeline = PipelineWrappers.WrapWithProcessors(
                    pipeline, h.RequestType, h.ResponseType, matchedPre, matchedPost);
            }

            registry.Register(h.RequestType, pipeline);
        }

        registry.ToFrozen();
        return registry;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Candidate types
    // ─────────────────────────────────────────────────────────────────────────

    private static List<Type> CollectTypes(MediatorBuilder builder) {
        List<System.Reflection.Assembly> assemblies = [.. builder.AssemblyMarkers.Select(t => t.Assembly).Distinct()];

        List<Type> allTypes = [..
            assemblies
            .SelectMany(a => a.GetTypes())
            .Where(t => t.IsClass && !t.IsAbstract && !t.IsGenericTypeDefinition)
        ];

        // Merge manual registrations
        allTypes.AddRange(builder.ManualHandlers);
        allTypes.AddRange(builder.ManualPreProcessors);
        allTypes.AddRange(builder.ManualPostProcessors);
        return [.. allTypes.Distinct()];
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Behavior list construction (user-defined + attribute-driven built-ins)
    // ─────────────────────────────────────────────────────────────────────────

    private static List<BehaviorRegistration> FindBehaviors(MediatorBuilder builder, HandlerDescriptor h) {
        List<BehaviorRegistration> validBehaviors = [];

        // 1. User-defined open/command/query behaviors
        foreach(BehaviorRegistryItem behaviorItem in builder.Behaviors) {
            if(!IsCategoryMatch(h.RequestType, behaviorItem.Category))
                continue;

            if(!IsCompatible(behaviorItem.Type, h.RequestType, h.ResponseType))
                continue;

            Type closedBehavior = behaviorItem.Type.MakeGenericType(h.RequestType, h.ResponseType);
            validBehaviors.Add(new BehaviorRegistration(closedBehavior, behaviorItem.Lifetime));
        }

        // 2. Attribute-driven built-in behaviors — auto-injected, no user config needed
        TryAddAttributeBehavior<RetryAttribute>(
            h, typeof(RetryBehavior<,>), validBehaviors);

        TryAddAttributeBehavior<TimeoutAttribute>(
            h, typeof(TimeoutBehavior<,>), validBehaviors);

        TryAddAttributeBehavior<RateLimitAttribute>(
            h, typeof(RateLimitBehavior<,>), validBehaviors);

        return validBehaviors;
    }

    private static void TryAddAttributeBehavior<TAttribute>(
        HandlerDescriptor h,
        Type openBehaviorType,
        List<BehaviorRegistration> validBehaviors)
        where TAttribute : Attribute {

        if(h.RequestType.GetCustomAttribute<TAttribute>(inherit: false) is null)
            return;

        Type closed = openBehaviorType.MakeGenericType(h.RequestType, h.ResponseType);
        validBehaviors.Add(new BehaviorRegistration(closed, ServiceLifetime.Singleton));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Discovery helpers
    // ─────────────────────────────────────────────────────────────────────────

    private static List<HandlerDescriptor> FindHandlers(List<Type> allTypes) {
        IEnumerable<HandlerDescriptor> handlers = allTypes
            .SelectMany(t => t.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
                .Select(i => new HandlerDescriptor(
                    i.GetGenericArguments()[0],
                    i.GetGenericArguments()[1],
                    t,
                    IsStream: false)));

        IEnumerable<HandlerDescriptor> streamHandlers = allTypes
            .SelectMany(t => t.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IStreamRequestHandler<,>))
                .Select(i => new HandlerDescriptor(
                    i.GetGenericArguments()[0],
                    i.GetGenericArguments()[1],
                    t,
                    IsStream: true)));

        return handlers.Concat(streamHandlers).ToList();
    }

    private static List<ExceptionHandlerDescriptor> FindExceptionHandlers(List<Type> allTypes) {
        return [.. allTypes.SelectMany(t => t.GetInterfaces()
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequestExceptionHandler<,,>))
            .Select(i => new ExceptionHandlerDescriptor(i, t)))];
    }

    private static List<ProcessorDescriptor> FindPreProcessors(List<Type> allTypes) {
        return [.. allTypes.SelectMany(t =>
                t.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequestPreProcessor<,>))
            .Select(i => new ProcessorDescriptor(
                i.GetGenericArguments()[0],
                i.GetGenericArguments()[1],
                t)))];
    }

    private static List<ProcessorDescriptor> FindPostProcessors(List<Type> allTypes) {
        return [.. allTypes.SelectMany(
                    t => t.GetInterfaces()
                    .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequestPostProcessor<,>))
            .Select(i => new ProcessorDescriptor(
                i.GetGenericArguments()[0],
                i.GetGenericArguments()[1],
                t)))];
    }

    /// <summary>
    /// Returns processor implementation types that are compatible with
    /// the given request/response type pair.
    /// Supports exact match and base-type polymorphism.
    /// </summary>
    private static List<Type> MatchProcessors(
        List<ProcessorDescriptor> descriptors, Type requestType, Type responseType) {
        return [.. descriptors
            .Where(p => p.RequestType.IsAssignableFrom(requestType) && p.ResponseType == responseType)
            .Select(p => p.Implementation)];
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Behavior compatibility
    // ─────────────────────────────────────────────────────────────────────────

    private static bool IsCategoryMatch(Type requestType, BehaviorCategory category) {
        return category switch {
            BehaviorCategory.All => true,
            BehaviorCategory.Command => IsAssignableToGenericType(requestType, typeof(ICommand<>)),
            BehaviorCategory.Query => IsAssignableToGenericType(requestType, typeof(IQuery<>)),
            BehaviorCategory.Stream => IsAssignableToGenericType(requestType, typeof(IStreamRequest<>)),
            _ => false
        };
    }

    private static bool IsAssignableToGenericType(Type givenType, Type genericType) {
        return givenType.GetInterfaces()
            .Any(it =>
                it.IsGenericType
                && it.GetGenericTypeDefinition() == genericType)
                || (givenType.IsGenericType && givenType.GetGenericTypeDefinition() == genericType);
    }

    private static bool IsCompatible(Type openBehaviorType, Type requestType, Type responseType) {
        Type[] args = openBehaviorType.GetGenericArguments();
        Type requestParam = args[0];
        Type[] constraints = requestParam.GetGenericParameterConstraints();

        foreach(Type constraint in constraints) {
            Type check = constraint;
            if(constraint.IsGenericType && constraint.ContainsGenericParameters)
                check = constraint.GetGenericTypeDefinition().MakeGenericType(responseType);

            if(!check.IsAssignableFrom(requestType))
                return false;
        }
        return true;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Descriptors (internal records)
    // ─────────────────────────────────────────────────────────────────────────

    private sealed record HandlerDescriptor(Type RequestType, Type ResponseType, Type Implementation, bool IsStream);
    private sealed record ExceptionHandlerDescriptor(Type Interface, Type Implementation);
    private sealed record ProcessorDescriptor(Type RequestType, Type ResponseType, Type Implementation);
    private sealed record BehaviorRegistration(Type Type, ServiceLifetime Lifetime);
}
