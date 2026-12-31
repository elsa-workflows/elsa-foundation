using System.Text.Json.Serialization;

namespace Elsa.AI.Api.Proposals;

internal sealed class AssistantProposalDecisionRequest
{
    [JsonIgnore] // From the route.
    public string ProposalId { get; set; } = string.Empty;

    /// <summary>The revision the user reviewed.</summary>
    public string? Revision { get; set; }

    public string? Comment { get; set; }

    /// <summary>Why the user denied it, when <see cref="Comment"/> doesn't say.</summary>
    public string? Reason { get; set; }
}
