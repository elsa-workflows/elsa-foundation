namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>The start that an activation strategy decides about.</summary>
/// <param name="DefinitionId">The workflow definition, which all versions of a workflow share.</param>
/// <param name="CorrelationId">The correlation id the run starts with, if any.</param>
public sealed record WorkflowActivationContext(string DefinitionId, string? CorrelationId);
