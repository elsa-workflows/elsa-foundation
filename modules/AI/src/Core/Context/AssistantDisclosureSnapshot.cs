using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Context;

/// <summary>One complete context/result disclosure whose originals remain dependencies of a provider transcript.</summary>
/// <remarks>Snapshots preserve grouping and distinct versions of the same attachment identity. They do not authorize execution.</remarks>
public sealed record AssistantDisclosureSnapshot(
    IReadOnlyCollection<AssistantContextAttachment> Context,
    IReadOnlyList<AssistantToolResult> ToolResults);
