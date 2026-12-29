using Elsa.Workflows.Publishing.Api.Models;
using System.Text.Json.Serialization;

namespace Elsa.Workflows.Publishing.Api.Requests;

internal sealed record PublishActivityDraft(
    [property: JsonIgnore] string DraftId,
    long ExpectedDraftRevision,
    string? ExpectedDefinitionHeadVersionId,
    string Version,
    string ReviewToken,
    string IdempotencyKey);
