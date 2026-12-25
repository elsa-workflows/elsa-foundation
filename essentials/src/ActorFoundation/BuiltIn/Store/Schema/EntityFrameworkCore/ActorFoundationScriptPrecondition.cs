using Elsa.Persistence.EntityFramework;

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
        var history = ActorFoundationStorePrecondition.Table(context, ActorFoundationEfModule.HistoryTableName);
        var marker = ActorFoundationStorePrecondition.Table(context, ActorFoundationStorePrecondition.MarkerTable);
        // Without a configured schema, the migrations create their tables in the first schema of the search path. A store in a later one
        // is another store.
        var schema = EfSchemaOptionsExtension.Find(context) is null ? "quote_ident(current_schema()) || '.' || " : "";

        return $"""
            DO $ELSA$
            DECLARE
                unknown text;
                latest text;
                expected text;
                actual text;
            BEGIN
                IF to_regclass({schema}'{history}') IS NOT NULL THEN
                    SELECT string_agg("MigrationId", ', ' ORDER BY "MigrationId") INTO unknown FROM {history}
                        WHERE "MigrationId" NOT IN ({Ids(markers)});
                    SELECT max("MigrationId" COLLATE "C") INTO latest FROM {history};
                END IF;
                IF unknown IS NOT NULL THEN
                    RAISE EXCEPTION 'The workflow engine''s database has migrations this script does not know: %.', unknown
                        USING HINT = '{Remedy}';
                END IF;
                -- Null without a migration history: then there must be no marker either.
                expected := CASE latest
                    {Versions(markers)}
                END;
                IF to_regclass({schema}'{marker}') IS NOT NULL THEN
                    SELECT concat_ws('/', "StoreSchema", "MessageProtocol", "JournalCodec") INTO actual FROM {marker} WHERE "Id" = 1;
                END IF;
                IF actual IS DISTINCT FROM expected THEN
                    RAISE EXCEPTION 'The workflow engine''s store has version %, expected %.', coalesce(actual, 'none'), coalesce(expected, 'none')
                        USING HINT = '{Remedy}';
                END IF;
            END $ELSA$;
            """;
    }

    public static string SqlServer(ActorFoundationDbContext context)
    {
        var markers = ActorFoundationStorePrecondition.Markers(context);
        var history = ActorFoundationStorePrecondition.Table(context, ActorFoundationEfModule.HistoryTableName);
        var marker = ActorFoundationStorePrecondition.Table(context, ActorFoundationStorePrecondition.MarkerTable);

        return $"""
            DECLARE @unknown nvarchar(max), @latest nvarchar(150), @expected nvarchar(100), @actual nvarchar(100), @refusal nvarchar(2048) = (
            {ActorFoundationSqlServerDbContext.SettingRefusalSql});
            IF OBJECT_ID(N'{history}') IS NOT NULL
            BEGIN
                SELECT @unknown = STRING_AGG([MigrationId], N', ') FROM {history} WHERE [MigrationId] NOT IN ({Ids(markers)});
                SELECT @latest = MAX([MigrationId]) FROM {history};
            END;
            -- Null without a migration history: then there must be no marker either.
            SET @expected = CASE @latest
                {Versions(markers)}
            END;
            IF OBJECT_ID(N'{marker}') IS NOT NULL
                SELECT @actual = CONCAT([StoreSchema], N'/', [MessageProtocol], N'/', [JournalCodec]) FROM {marker} WHERE [Id] = 1;
            IF @refusal IS NULL AND @unknown IS NOT NULL
                SET @refusal = CONCAT(N'The workflow engine''s database has migrations this script does not know: ', @unknown, N'. {Remedy}');
            IF @refusal IS NULL AND COALESCE(@actual, N'none') <> COALESCE(@expected, N'none')
                SET @refusal = CONCAT(N'The workflow engine''s store has version ', COALESCE(@actual, N'none'), N', expected ', COALESCE(@expected, N'none'), N'. {Remedy}');
            -- THROW prints nothing when a name in the message has a single percent sign.
            SET @refusal = REPLACE(@refusal, N'%', N'%%');
            IF @refusal IS NOT NULL
                THROW 50000, @refusal, 1;
            """;
    }

    /// <remarks>It runs inside the script's stored procedure. A message of MySQL has at most 128 characters.</remarks>
    public static string MySql(ActorFoundationDbContext context)
    {
        var markers = ActorFoundationStorePrecondition.Markers(context);
        var history = ActorFoundationEfModule.HistoryTableName;
        const string marker = ActorFoundationStorePrecondition.MarkerTable;

        return $"""
            BEGIN
                DECLARE elsa_unknown, elsa_latest, elsa_expected, elsa_actual text;
                DECLARE elsa_refusal varchar(128);
                IF {Exists(history)} THEN
                    SELECT MIN(`MigrationId`) INTO elsa_unknown FROM `{history}` WHERE `MigrationId` NOT IN ({Ids(markers)});
                    SELECT MAX(`MigrationId`) INTO elsa_latest FROM `{history}`;
                END IF;
                -- Null without a migration history: then there must be no marker either.
                SET elsa_expected = CASE elsa_latest
                    {Versions(markers)}
                END;
                IF {Exists(marker)} THEN
                    SELECT MAX(CONCAT_WS('/', `StoreSchema`, `MessageProtocol`, `JournalCodec`)) INTO elsa_actual FROM `{marker}` WHERE `Id` = 1;
                END IF;
                IF elsa_unknown IS NOT NULL THEN
                    SET elsa_refusal = LEFT(CONCAT('Use a new database: this one has a migration the script does not know, ', elsa_unknown), 128);
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = elsa_refusal;
                END IF;
                IF NOT (elsa_actual <=> elsa_expected) THEN
                    SET elsa_refusal = CONCAT('Use a new database: the store has version ', COALESCE(elsa_actual, 'none'), ', expected ', COALESCE(elsa_expected, 'none'));
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = elsa_refusal;
                END IF;
            END;
            """;

        static string Exists(string table) =>
            $"EXISTS (SELECT * FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = '{table}')";
    }

    private const string Remedy = "Use a new database, or the Elsa version that created this one.";

    private static string Ids(Dictionary<string, string> markers) => string.Join(", ", markers.Keys.Select(id => $"'{id}'"));

    private static string Versions(Dictionary<string, string> markers) =>
        string.Join("\n        ", markers.Select(version => $"WHEN '{version.Key}' THEN '{version.Value}'"));
}
