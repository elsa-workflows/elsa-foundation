namespace Elsa.Primitives.Models;

/// <summary>The JSON shape every value of a declared type has (spec 1228 FR-021a).</summary>
public enum DeclaredJsonShape
{
    /// <summary>The declaration does not say; only the value itself shows its shape.</summary>
    Unknown,

    /// <summary>A JSON object.</summary>
    Object,

    /// <summary>A JSON array.</summary>
    Array,

    /// <summary>A JSON string, number or boolean.</summary>
    SingleValue
}

/// <summary>Compares declared JSON shapes.</summary>
public static class DeclaredJsonShapeExtensions
{
    /// <summary>
    /// Whether a value declared with <paramref name="source"/> may fill a target that needs <paramref name="target"/>.
    /// An unknown shape on either side is decided at run time (spec 1228 FR-021a).
    /// </summary>
    public static bool CanFill(this DeclaredJsonShape source, DeclaredJsonShape target) =>
        source == target || source == DeclaredJsonShape.Unknown || target == DeclaredJsonShape.Unknown;
}
