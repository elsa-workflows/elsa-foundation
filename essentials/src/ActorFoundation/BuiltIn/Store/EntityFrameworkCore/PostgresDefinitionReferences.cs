using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

// Definition twins need the referenced keys but must not install foreign-key triggers on live tables.
// Copy the keys into rollback-only tables before rendering the twins; LIKE takes an ACCESS SHARE lock.
internal sealed class PostgresDefinitionReferences
{
    private static readonly string[] Tables =
    [
        "Partitions", "FoundationRootIssuer", "FoundationRootBirths", "Subscriptions",
        "FoundationEventStartSlots", "FoundationPublicEventPublications"
    ];

    internal string Prefix { get; } = "kref_" + Guid.NewGuid().ToString("N")[..16] + "_";

    internal async Task CreateAsync(KernelDb db, CancellationToken token)
    {
        foreach (var table in Tables)
            await db.Database.ExecuteSqlRawAsync($"""CREATE TABLE "{Prefix}{table}" (LIKE "{table}" INCLUDING INDEXES)""", token);
    }

    internal string Rewrite(string definition)
    {
        foreach (var table in Tables)
            definition = definition.Replace($"""REFERENCES "{table}" """, $"""REFERENCES "{Prefix}{table}" """, StringComparison.Ordinal);
        return definition;
    }
}
