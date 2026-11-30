namespace Wiaoj.Resilience;

/// <summary>
/// Factory contract for creating and resolving configured <see cref="IResiliencePipeline"/> instances.
/// </summary>
public interface IResiliencePipelineFactory {
    /// <summary>Resolves a resilience pipeline configured for the strongly-typed policy tag.</summary>
    IResiliencePipeline Create<TPolicy>() where TPolicy : notnull;

    /// <summary>Resolves a resilience pipeline registered under the specified policy name.</summary>
    IResiliencePipeline Create(string policyName);

    /// <summary>Resolves the default fallback resilience pipeline.</summary>
    IResiliencePipeline Create();
}