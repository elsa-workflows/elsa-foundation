namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;

/// <summary>
/// Stops the generated script on a database that is not this engine's store. The script itself looks only at migration names, so it
/// would report success on a store with another version (#6906).
/// </summary>
internal static class ActorFoundationScriptPrecondition
{
    public static string PostgreSql(ActorFoundationDbContext context)
    {
        var markers = ActorFoundationStorePrecondition.Markers(context);
        var history = $"\"{ActorFoundationEfModule.HistoryTableName}\"";

        return $"""
            DO $ELSA$
            DECLARE
                -- Where the migrations create their tables. A store in a later schema of the search path is another store.
                schema text := quote_ident(current_schema()) || '.';
                unknown text;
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
                -- Null without a migration history: then there must be no marker either.
                expected := CASE latest
                    {string.Join("\n        ", markers.Select(marker => $"WHEN '{marker.Key}' THEN '{marker.Value}'"))}
                END;
                IF to_regclass(schema || '"KernelStoreVersions"') IS NOT NULL THEN
                    SELECT concat_ws('/', "StoreSchema", "MessageProtocol", "JournalCodec") INTO actual FROM "KernelStoreVersions" WHERE "Id" = 1;
                END IF;
                IF actual IS DISTINCT FROM expected THEN
                    RAISE EXCEPTION 'The workflow engine''s store has version %, expected %.', coalesce(actual, 'none'), coalesce(expected, 'none')
                        USING HINT = 'Use a new database, or the Elsa version that created this one.';
                END IF;
            END $ELSA$;
            """;
    }
}
