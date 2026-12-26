using Elsa.Weaver.Core.Tools;

namespace Elsa.Weaver.Core.Context;

/// <summary>One complete context/result disclosure whose originals remain dependencies of a provider transcript.</summary>
/// <remarks>Snapshots preserve grouping and distinct versions of the same attachment identity. They do not authorize execution.</remarks>
public sealed record WeaverDisclosureSnapshot(
    IReadOnlyCollection<WeaverContextAttachment> Context,
    IReadOnlyList<WeaverToolResult> ToolResults);
