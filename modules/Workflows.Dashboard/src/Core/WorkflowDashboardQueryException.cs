namespace Elsa.Workflows.Dashboard.Core;

/// <summary>A dashboard query is invalid or exceeds a bounded reader's limits.</summary>
public sealed class WorkflowDashboardQueryException(string message) : Exception(message);
