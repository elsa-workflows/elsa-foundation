using Elsa.Workflows.Design.Api.Models;
using System.Text.Json;

namespace Elsa.Workflows.Design.Api.Endpoints.Definitions.DeletePermanently;

internal sealed record DeleteDefinitionPermanently(string? OperationKey, string DefinitionId);
