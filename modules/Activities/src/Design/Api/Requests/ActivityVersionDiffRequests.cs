using Elsa.Activities.Design.Api.Models;
using System.Text.Json.Serialization;

namespace Elsa.Activities.Design.Api.Requests;

internal sealed record CompareActivityVersions(
    string FromVersionId,
    string ToVersionId);

internal sealed record PreviewActivityDraftDiff(
    [property: JsonIgnore] string DraftId,
    long ExpectedRevision,
    string? BaseVersionId = null);
