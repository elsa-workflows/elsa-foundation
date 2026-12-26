using Elsa.Activities.Design.Api.Models;

namespace Elsa.Activities.Design.Api.Requests;

internal sealed record GetActivityDependencies(
    string VersionId,
    string Direction = "outbound",
    bool Transitive = false,
    string Include = "versions",
    string? Cursor = null,
    int? Limit = null);
