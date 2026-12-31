namespace Elsa.Attention.Api;

/// <summary>Repeat <c>contributorId</c> to select contributors. Leave it out for all the caller may see.</summary>
internal sealed record GetAttentionItemsRequest(IReadOnlyList<string>? ContributorId = null);
