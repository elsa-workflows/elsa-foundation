namespace Elsa.Attention.Core;

/// <summary>Collects the items the caller may see. A contributor that fails or takes too long doesn't affect the others.</summary>
public interface IAttentionAggregationService
{
    /// <exception cref="AttentionQueryException">The query selects an empty or unknown contributor.</exception>
    Task<AttentionAggregationResult> AggregateAsync(
        AttentionQuery query,
        CancellationToken cancellationToken = default);
}
