using Elsa.Primitives.Models;

namespace Elsa.Activities;

/// <summary>
/// Adds presentation metadata or a fixed key to an output of an activity. Every public property of the result is an output,
/// also without this attribute; <see cref="ActivityIgnoreAttribute"/> keeps one out.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class OutputAttribute : Attribute
{
    public string? Key { get; init; }
    public string? Path { get; init; }

    /// <summary>
    /// The human-readable label shown for this output in the designer. When omitted, reconciliation derives a
    /// humanized label from the CLR property name.
    /// </summary>
    public string? DisplayName { get; init; }

    /// <summary>Optional help text shown alongside the output in the designer.</summary>
    public string? Description { get; init; }

    /// <summary>
    /// Whether every completion must give the output, if only as null; one without it faults the activity. Without this
    /// attribute an output is optional.
    /// </summary>
    public bool IsRequired { get; init; } = true;

    public bool HasSourceRepresentation { get; init; }
    public ValueRepresentation SourceRepresentation { get; init; }
}
