using Elsa.Serialization.Core;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Provider-neutral semantic replay identity, excluding provider-assigned positions.</summary>
internal static class RuntimeHistoryIdentity
{
    // Opaque identity code units retain their existing lossless framing; carried JSON is
    // canonical JSON. All stages share the sole hash profile and freeze at first stable.
    private static string Hash<T>(T value) => JsonHashInput.Hash(RuntimeJsonHashProjection.Project(value));
    public static string CreateId(string logicalCheckpointId, string name, string subject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalCheckpointId); ArgumentException.ThrowIfNullOrWhiteSpace(name); ArgumentNullException.ThrowIfNull(subject);
        return "history:" + Hash(new { logicalCheckpointId, name, subject });
    }

    /// <summary>Hashes ordered nullable query/access fields without replacing opaque UTF-16 code units.</summary>
    public static string CreateBinding(IReadOnlyList<string?> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return Hash(fields);
    }
}
