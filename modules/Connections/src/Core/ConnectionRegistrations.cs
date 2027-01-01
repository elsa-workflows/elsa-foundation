namespace Elsa.Connections.Core;

internal static class ConnectionRegistrations
{
    public static T[] RequireUnique<T>(IEnumerable<T> registrations, Func<T, string> key, string description)
    {
        var items = registrations.ToArray();
        var duplicates = items
            .GroupBy(key, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        if (duplicates.Length > 0)
            throw new InvalidOperationException($"Duplicate {description}: {string.Join(", ", duplicates)}.");

        return items;
    }
}
