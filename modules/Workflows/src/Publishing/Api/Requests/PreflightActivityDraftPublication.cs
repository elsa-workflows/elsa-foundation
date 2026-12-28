using Elsa.Workflows.Publishing.Api.Models;
using System.Text.Json.Serialization;

namespace Elsa.Workflows.Publishing.Api.Requests;

internal sealed record PreflightActivityDraftPublication(
    [property: JsonIgnore] string DraftId,
    long ExpectedDraftRevision,
    string? ExpectedDefinitionHeadVersionId)
{
    public string? Version { get; init; }
}

internal sealed record GetActivityPublicationReceipt(
    [property: JsonIgnore] string IdempotencyKey);
