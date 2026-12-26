using Elsa.Workflows.Design.Api.Models;

namespace Elsa.Workflows.Design.Api.Endpoints.Definitions.List;

internal sealed record ListDefinitions(
    string? Id,
    string? Name,
    string? SearchTerm,
    string? Description,
    bool? TenantAgnostic,
    string? State = null
);
