using System.Collections.Frozen;
using System.Text;
using Elsa.Actors.Storage;

namespace Elsa.Actors.Durable;

/// <summary>
/// The labels a start gives its actor's first header. A durable start carries them as one canonical text (ordinally
/// sorted name and value pairs) so that two starts with the same labels compare equal and fingerprint alike.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public static class StartLabels
{
    /// <summary>The label naming the executable a root runs. Its birth records the value for <see cref="Executable"/> reads, so it is limited as a name is.</summary>
    internal const string ExecutableLabel = "executable";

    /// <summary>The canonical text of <paramref name="labels"/>, or null when there are none.</summary>
    /// <exception cref="ArgumentException">The labels exceed the header's label limit.</exception>
    public static string? Encode(IReadOnlyDictionary<string, string>? labels)
    {
        if (labels is null || labels.Count == 0) return null;
        // PostgreSQL text cannot hold NUL, and a label reaches the birth row as text: such a start is refused here.
        if (labels.Count > HeaderLimits.MaxLabels || labels.Any(pair => pair.Key is null || pair.Value is null ||
                Encoding.UTF8.GetByteCount(pair.Key) > HeaderLimits.MaxLabelBytes || Encoding.UTF8.GetByteCount(pair.Value) > HeaderLimits.MaxLabelBytes ||
                pair.Key.Contains('\0') || pair.Value.Contains('\0')))
            throw new ArgumentException($"A start carries at most {HeaderLimits.MaxLabels} labels of at most 1,024 bytes per key and value, without NUL.", nameof(labels));
        if (labels.TryGetValue(ExecutableLabel, out var executable) && !FoundationMetadataLimits.FitsName(executable))
            throw new MetadataLimitExceeded(nameof(labels), FoundationMetadataLimits.NameBytes);
        return DurableKeyJson.Write(labels.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray());
    }

    /// <summary>Encodes <paramref name="labels"/>, or answers false when they exceed the label limits.</summary>
    public static bool TryEncode(IReadOnlyDictionary<string, string>? labels, out string? encoded)
    {
        try { encoded = Encode(labels); return true; }
        catch (ArgumentException) { encoded = null; return false; }
    }

    internal static FrozenDictionary<string, string> Decode(string? labels) => labels is null
        ? FrozenDictionary<string, string>.Empty
        : DurableKeyJson.Read<KeyValuePair<string, string>[]>(labels).ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The executable label of a start, which its birth row records.</summary>
    public static string? Executable(StartSpec? spec) =>
        spec?.Labels is { } labels ? Decode(labels).GetValueOrDefault(ExecutableLabel) : null;

    /// <summary>Whether a header's labels are exactly the ones the start gave it.</summary>
    internal static bool Match(IReadOnlyDictionary<string, string> header, string? labels)
    {
        var expected = Decode(labels);
        return header.Count == expected.Count && expected.All(pair => header.TryGetValue(pair.Key, out var value) && value == pair.Value);
    }
}
