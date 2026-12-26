using Elsa.Workflows.Design.Api.Models;
using System.Text.Json;

namespace Elsa.Workflows.Design.Api.Endpoints.Definitions.SoftDelete;

internal sealed record SoftDeleteDefinition(string? OperationKey, string DefinitionId, string? Reason = null);
