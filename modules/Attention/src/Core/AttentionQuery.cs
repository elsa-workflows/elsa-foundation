using System.Security.Claims;

namespace Elsa.Attention.Core;

public sealed record AttentionQueryContext(ClaimsPrincipal Principal, string? TenantId);

public sealed record AttentionQuery(
    AttentionQueryContext Context,
    IReadOnlyCollection<string>? ContributorIds = null);

/// <summary>The caller selected contributors that cannot be selected. The message is safe to return.</summary>
public sealed class AttentionQueryException(string message) : Exception(message);
