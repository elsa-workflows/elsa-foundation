namespace Elsa.Connections.Core.Types;

public sealed record AllowedHostsPolicy(string Kind, IReadOnlyList<string> Hosts)
{
    public const string AnyKind = "any";
    public const string FixedKind = "fixed";
    public const string UserDeclaredKind = "user-declared";

    public static AllowedHostsPolicy Any { get; } = new(AnyKind, []);

    public static AllowedHostsPolicy UserDeclared { get; } = new(UserDeclaredKind, []);

    public static AllowedHostsPolicy Fixed(params string[] hosts) => new(FixedKind, hosts);

    public bool Allows(Uri requestUri)
    {
        ArgumentNullException.ThrowIfNull(requestUri);
        if (string.Equals(Kind, AnyKind, StringComparison.Ordinal))
            return true;

        var host = requestUri.IdnHost;
        foreach (var pattern in Hosts)
        {
            if (HostMatches(host, pattern))
                return true;
        }

        return false;
    }

    /// <summary>
    /// True when this policy allows every host that <paramref name="other"/> allows. False when <paramref name="other"/>
    /// names no host, because then nothing is known about where it leads.
    /// </summary>
    public bool Covers(AllowedHostsPolicy other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (string.Equals(Kind, AnyKind, StringComparison.Ordinal))
            return true;

        return !string.Equals(other.Kind, AnyKind, StringComparison.Ordinal) && other.Hosts.Count > 0 &&
            other.Hosts.All(host => Hosts.Any(pattern => PatternCovers(pattern, host)));
    }

    // "*.example.com" covers "*.eu.example.com", because it covers every host that ends with ".eu.example.com".
    private static bool PatternCovers(string pattern, string other)
    {
        var trimmed = other.Trim();
        return string.Equals(pattern.Trim(), trimmed, StringComparison.OrdinalIgnoreCase) || HostMatches(trimmed, pattern);
    }

    private static bool HostMatches(string host, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return false;

        var trimmed = pattern.Trim();
        if (trimmed.StartsWith("*.", StringComparison.Ordinal))
        {
            // Keep the leading dot so "*.example.com" matches "api.example.com" and not
            // "example.com", "evilexample.com", or "api.example.com.evil".
            var suffix = trimmed[1..];
            return host.Length > suffix.Length && host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(host, trimmed, StringComparison.OrdinalIgnoreCase);
    }
}
