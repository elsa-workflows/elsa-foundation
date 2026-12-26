using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;

/// <summary>
/// Recognizes a store whose version is not the one its migration history leaves, before anything is applied to it (#6906).
/// <see cref="ActorFoundationScriptPrecondition"/> checks the same marker inside a generated script. That one also refuses migrations it
/// does not know, because a script never runs beside a newer version.
/// </summary>
internal static class ActorFoundationStorePrecondition
{
    public const string MarkerTable = "elsa_engine_store_version";

    /// <summary>The table's name in SQL, with the schema this context was bound to. The command line sets no search path.</summary>
    public static string Table(ActorFoundationDbContext context, string name) =>
        context.GetService<ISqlGenerationHelper>().DelimitIdentifier(name, EfSchemaOptionsExtension.Find(context));

    /// <param name="hasMarkerSql">The query for whether the table with the version marker exists.</param>
    /// <param name="settingRefusalSql">The query for why the engine can't use the database's settings, or null. It returns no row when it can.</param>
    public static async Task<string?> GetRefusalAsync(ActorFoundationDbContext context, string hasMarkerSql, CancellationToken cancellationToken,
        string? settingRefusalSql = null)
    {
        if (!await context.GetService<IRelationalDatabaseCreator>().ExistsAsync(cancellationToken)) return null;
        if (settingRefusalSql is not null && await context.Database.SqlQueryRaw<string>(settingRefusalSql).SingleOrDefaultAsync(cancellationToken) is { } refusal)
            return refusal;
        var applied = await ReadAppliedAsync();
        while (true)
        {
            var actual = await ReadMarkerAsync();
            // Another host may be migrating this database, so the marker counts only between two equal histories.
            var before = applied;
            applied = await ReadAppliedAsync();
            if (!applied.SequenceEqual(before, StringComparer.Ordinal)) continue;

            // A newer build may have added migrations. This build can run beside it while the version stays the same.
            var markers = Markers(context);
            var expected = applied.Where(markers.ContainsKey).Max(StringComparer.Ordinal) is { } latest ? markers[latest] : null;
            return actual == expected ? null
                : $"The workflow engine's store has version {actual ?? "none"}, and its migration history expects {expected ?? "none"}. " +
                  "Use a new database, or the Elsa version that created this one.";
        }

        async Task<List<string>> ReadAppliedAsync() => [.. await context.Database.GetAppliedMigrationsAsync(cancellationToken)];

        async Task<string?> ReadMarkerAsync() => await context.Database.SqlQueryRaw<bool>(hasMarkerSql).SingleAsync(cancellationToken) &&
            await context.Set<StoreVersionEntity>().AsNoTracking().SingleOrDefaultAsync(version => version.Id == 1, cancellationToken) is { } marker
                ? Marker(marker.StoreSchema, marker.MessageProtocol, marker.JournalCodec) : null;
    }

    /// <summary>The version marker that the store holds after each of this build's migrations, from the rows the migration's own model seeds.</summary>
    public static Dictionary<string, string> Markers(ActorFoundationDbContext context)
    {
        var migrations = context.GetService<IMigrationsAssembly>();
        return migrations.Migrations.ToDictionary(migration => migration.Key,
            migration => Marker(migration.Key, migrations.CreateMigration(migration.Value, context.Database.ProviderName!)), StringComparer.Ordinal);
    }

    private static string Marker(string id, Migration migration)
    {
        var marker = migration.TargetModel.FindEntityType(typeof(StoreVersionEntity).FullName!)?.GetSeedData()
            .SingleOrDefault(row => row[nameof(StoreVersionEntity.Id)] is 1);
        return marker is null
            ? throw new InvalidOperationException($"Migration '{id}' has no version marker, so nothing can check the store it leaves.")
            : Marker(marker[nameof(StoreVersionEntity.StoreSchema)], marker[nameof(StoreVersionEntity.MessageProtocol)], marker[nameof(StoreVersionEntity.JournalCodec)]);
    }

    private static string Marker(object? storeSchema, object? messageProtocol, object? journalCodec) => $"{storeSchema}/{messageProtocol}/{journalCodec}";
}
