namespace Elsa.Workflows.Runtime.Api.Requests;

/// <summary>
/// Spec 1249 (provisional): the shape a captured value is returned in. <see cref="Snapshot"/> is the stored diagnostic
/// tree (the default); <see cref="Plain"/> is the JSON value a complete tree describes. To be replaced by the
/// value-capture initiative's audited JSON read-back.
/// </summary>
public enum ValueFormat
{
    Snapshot,
    Plain
}

/// <summary>Reads the <c>format</c> query value of the reads that accept it.</summary>
public static class ValueFormats
{
    public const string PlainName = "plain";

    /// <summary>Absent or empty is <see cref="ValueFormat.Snapshot"/>; any value other than snapshot or plain is refused.</summary>
    public static ValueFormat Parse(string? format) =>
        string.IsNullOrWhiteSpace(format) || string.Equals(format, "snapshot", StringComparison.OrdinalIgnoreCase)
            ? ValueFormat.Snapshot
            : string.Equals(format, PlainName, StringComparison.OrdinalIgnoreCase)
                ? ValueFormat.Plain
                : throw new ArgumentException($"Unknown value format '{format}'. Use 'snapshot' or 'plain'.", nameof(format));
}
