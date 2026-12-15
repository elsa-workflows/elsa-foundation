using System.Text;

namespace Elsa.Activities;

/// <summary>One module's event-key namespace and the optional handling enabled for its waits.</summary>
public sealed record ActivityKeyNamespace(string Prefix, bool AllowsTestDelivery, bool TracksResumption);

/// <summary>The event-key namespaces declared in the current host composition.</summary>
public sealed class ActivityKeyRegistry
{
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
    }

    public ActivityKeyNamespace? Find(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        var separator = key.IndexOf(':');
        return separator > 0 && separator < key.Length - 1 && key.Length <= 1024 && Encoding.UTF8.GetByteCount(key) <= 1024
            ? _namespaces.GetValueOrDefault(key[..separator])
            : null;
    }
}
