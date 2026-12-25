using System.Text;

namespace Elsa.Activities;

/// <summary>One module's event-key namespace and the optional handling enabled for its waits.</summary>
public sealed record ActivityKeyNamespace(string Prefix, bool AllowsTestDelivery, bool TracksResumption)
{
    internal string? OwnerPrefix { get; init; }
}

/// <summary>The event-key namespaces declared in the current host composition.</summary>
public sealed class ActivityKeyRegistry
{
    /// <summary>The most UTF-8 bytes in an event key, its namespace included.</summary>
    public const int MaxKeyBytes = 256;

    private readonly Dictionary<string, ActivityKeyNamespace> _namespaces = new(StringComparer.Ordinal);

    public ActivityKeyRegistry(IEnumerable<ActivityKeyNamespace> namespaces)
    {
        foreach (var registration in namespaces)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(registration.Prefix);
            if (registration.Prefix.Contains(':') || registration.Prefix.Any(char.IsWhiteSpace))
                throw new ArgumentException($"'{registration.Prefix}' is not an event-key prefix.", nameof(namespaces));
            if (!_namespaces.TryAdd(registration.Prefix, registration))
                throw new ArgumentException($"Event-key prefix '{registration.Prefix}' is registered more than once.", nameof(namespaces));
        }
        foreach (var registration in _namespaces.Values)
            if (registration.OwnerPrefix is { } owner &&
                (!_namespaces.TryGetValue(owner, out var canonical) || canonical.OwnerPrefix is not null))
                throw new ArgumentException($"Event-key alias '{registration.Prefix}' does not name a canonical namespace.", nameof(namespaces));
    }

    /// <summary>Whether every database can store the key: it is at most <see cref="MaxKeyBytes"/> long and does not end with a space.</summary>
    public static bool Fits(string key) =>
        key.Length <= MaxKeyBytes && !key.EndsWith(' ') && Encoding.UTF8.GetByteCount(key) <= MaxKeyBytes;

    public ActivityKeyNamespace? Find(string key) =>
        FindRegistered(key) is { OwnerPrefix: null } registration ? registration : null;

    /// <summary>Finds a key a registered activity owns, including legacy wire aliases reserved to that module.</summary>
    public ActivityKeyNamespace? FindOwned(string key, string? ownerPrefix) =>
        FindRegistered(key) is { } registration &&
        StringComparer.Ordinal.Equals(registration.OwnerPrefix ?? registration.Prefix, ownerPrefix) ? registration : null;

    private ActivityKeyNamespace? FindRegistered(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        var separator = key.IndexOf(':');
        return separator > 0 && separator < key.Length - 1 && Fits(key)
            ? _namespaces.GetValueOrDefault(key[..separator])
            : null;
    }
}
