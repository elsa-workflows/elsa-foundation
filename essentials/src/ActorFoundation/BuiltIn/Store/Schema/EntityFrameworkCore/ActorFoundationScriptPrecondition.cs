using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;

/// <summary>
/// Stops the generated script on a database that is not this engine's store. The script itself looks only at migration names, so it
/// would report success on a store with another version (#6906).
/// </summary>
internal static class ActorFoundationScriptPrecondition
{
    public static string PostgreSql(ActorFoundationDbContext context)
    {
        var assembly = context.GetService<IMigrationsAssembly>();
        var migrations = assembly.Migrations.ToDictionary(
            migration => migration.Key,
            migration => assembly.CreateMigration(migration.Value, ActorFoundationPostgreSqlDbContext.ExpectedProviderName));
        var markers = migrations.ToDictionary(migration => migration.Key, migration => Marker(migration.Key, migration.Value));
        var tables = migrations.Values.SelectMany(migration => migration.UpOperations).OfType<CreateTableOperation>().Select(table => $"'\"{table.Name}\"'");
        var history = $"\"{ActorFoundationEfModule.HistoryTableName}\"";

        return $"""
            DO $ELSA$
            DECLARE
                -- Where the migrations create their tables. A store in a later schema of the search path is another store.
                schema text := quote_ident(current_schema()) || '.';
                unknown text;
                existing text;
                latest text;
                expected text;
                actual text;
            BEGIN
                IF to_regclass(schema || '{history}') IS NOT NULL THEN
                    SELECT string_agg("MigrationId", ', ' ORDER BY "MigrationId") INTO unknown FROM {history}
                        WHERE "MigrationId" NOT IN ({string.Join(", ", markers.Keys.Select(id => $"'{id}'"))});
                    SELECT max("MigrationId" COLLATE "C") INTO latest FROM {history};
                END IF;
                IF unknown IS NOT NULL THEN
                    RAISE EXCEPTION 'The workflow engine''s database has migrations this script does not know: %.', unknown
                        USING HINT = 'Use a new database, or the Elsa version that created this one.';
                END IF;
                IF latest IS NULL THEN
                    SELECT string_agg(name, ', ' ORDER BY name) INTO existing FROM unnest(ARRAY[{string.Join(", ", tables)}]) AS name
                        WHERE to_regclass(schema || name) IS NOT NULL;
                    IF existing IS NOT NULL THEN
                        RAISE EXCEPTION 'This database holds engine tables without a migration history: %. An earlier Elsa preview may have created them, and they cannot be upgraded.', existing
                            USING HINT = 'Use a new database, or delete these tables if they are the engine''s.';
                    END IF;
                    RETURN;
                END IF;
                expected := CASE latest
                    {string.Join("\n        ", markers.Select(marker => $"WHEN '{marker.Key}' THEN '{marker.Value}'"))}
                END;
                IF to_regclass(schema || '"KernelStoreVersions"') IS NOT NULL THEN
                    SELECT concat_ws('/', "StoreSchema", "MessageProtocol", "JournalCodec") INTO actual FROM "KernelStoreVersions" WHERE "Id" = 1;
                END IF;
                IF actual IS DISTINCT FROM expected THEN
                    RAISE EXCEPTION 'The workflow engine''s store has version %, expected %.', coalesce(actual, 'none'), expected
                        USING HINT = 'Use a new database, or the Elsa version that created this one.';
                END IF;
            END $ELSA$;
            """;
    }

    /// <summary>The version marker the store holds once <paramref name="migration"/> is its latest, from the rows the migration's own model seeds.</summary>
    private static string Marker(string id, Migration migration)
    {
        var marker = migration.TargetModel.FindEntityType(typeof(StoreVersionEntity).FullName!)?.GetSeedData()
            .SingleOrDefault(row => row[nameof(StoreVersionEntity.Id)] is 1);
        return marker is null
            ? throw new InvalidOperationException($"Migration '{id}' has no version marker, so a script cannot check the store it leaves.")
            : $"{marker[nameof(StoreVersionEntity.StoreSchema)]}/{marker[nameof(StoreVersionEntity.MessageProtocol)]}/{marker[nameof(StoreVersionEntity.JournalCodec)]}";
    }
}
