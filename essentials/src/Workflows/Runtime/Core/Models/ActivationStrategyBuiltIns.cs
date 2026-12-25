namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>The aliases of the built-in activation strategies.</summary>
public static class ActivationStrategyBuiltIns
{
    /// <summary>One active run per workflow.</summary>
    public const string Singleton = "Singleton";

    /// <summary>One active run per workflow and correlation id.</summary>
    public const string CorrelatedSingleton = "CorrelatedSingleton";

    /// <summary>One active run per correlation id, across all workflows that use this strategy.</summary>
    public const string Correlation = "Correlation";
}
