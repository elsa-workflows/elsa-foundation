namespace Elsa.Attention.Core;

/// <summary>Reports the conditions of one area that need a person. Register any number of them.</summary>
public interface IAttentionContributor
{
    AttentionContributorDescriptor Descriptor { get; }

    /// <summary>
    /// Runs only when the caller holds the descriptor's permission. Call
    /// <see cref="AttentionExecutionBudget.ConsumeDownstreamCall"/> before each query it sends elsewhere.
    /// </summary>
    Task<AttentionContribution> EvaluateAsync(
        AttentionContributorContext context,
        CancellationToken cancellationToken = default);
}
