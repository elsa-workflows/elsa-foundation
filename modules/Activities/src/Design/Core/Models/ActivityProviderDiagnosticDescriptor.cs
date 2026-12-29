namespace Elsa.Activities.Design.Core.Models;

/// <summary>
/// Declared public copy and an optional fixed editor location for one provider-owned diagnostic code.
/// These values must be static guidance, without user content or infrastructure details.
/// </summary>
public sealed record ActivityProviderDiagnosticDescriptor(
    string Code,
    string Message,
    string Remediation,
    string? JsonPointer = null,
    string? ActionLabel = null)
{
    /// <summary>
    /// Optional static pointer template. One {index} segment permits a canonical index from 0 through 9999. A last
    /// segment {path} permits any place below it, for content that nests, as long as it consists of plain names and indices.
    /// </summary>
    public string? JsonPointerPattern { get; init; }
}
