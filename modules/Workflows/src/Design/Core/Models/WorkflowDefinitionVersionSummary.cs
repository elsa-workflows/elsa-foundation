namespace Elsa.Workflows.Design.Core.Models;

/// <param name="RestoredFromVersion">The number of the version whose content this version restored.</param>
public sealed record WorkflowDefinitionVersionSummary(string Id, string Version, DateTimeOffset CreatedAt, string? RestoredFromVersion = null);
