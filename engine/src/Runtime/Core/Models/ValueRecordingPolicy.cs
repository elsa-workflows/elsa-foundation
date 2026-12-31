namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>The published workflow's choice to record the values of its runs.</summary>
/// <param name="RetentionDays">How many days the values are kept, or null for the host's period.</param>
public sealed record ValueRecordingPolicy(int? RetentionDays);
