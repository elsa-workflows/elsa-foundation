using Elsa.Workflows.Design.Api.Models;
using System.Text.Json;

namespace Elsa.Workflows.Design.Api.Endpoints.Definitions.Restore;

internal sealed record RestoreDefinition(string? OperationKey, string DefinitionId);
