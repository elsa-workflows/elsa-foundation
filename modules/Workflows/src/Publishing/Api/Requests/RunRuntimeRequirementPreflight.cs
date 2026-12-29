using Elsa.Workflows.Publishing.Api.Models;

namespace Elsa.Workflows.Publishing.Api.Requests;

internal sealed record RunRuntimeRequirementPreflight(
    string Scope,
    IReadOnlyList<string>? ArtifactIds);
