using Elsa.Workflows.Design.Api.Models;
using System.Text.Json;

namespace Elsa.Workflows.Design.Api.Endpoints.Definitions.UpdateMetadata;

internal sealed record UpdateDefinitionMetadata(
    string? OperationKey,
    string DefinitionId,
    string? Name = null,
    JsonElement? Description = null);
