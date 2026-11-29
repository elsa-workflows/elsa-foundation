namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // Local prototype. The installed trigger and reader must agree on the mode.
    private static readonly bool AsyncPostgresPlayback =
        Environment.GetEnvironmentVariable("ELSA_EXPERIMENTAL_POSTGRES_ASYNC_PLAYBACK") == "1";
    private const string AsyncPlaybackQueue = "FoundationPlaybackPending";
    private const string AsyncPlaybackCursor = "FoundationPlaybackCursor";
    private const string AsyncPlaybackProjector = "kernel_project_playback_entry";
    private const string AsyncPlaybackBatch = "kernel_project_playback_batch";

    private static string AsyncPlaybackSourceRelations =>
        $""", pg_catalog.to_regclass('"{AsyncPlaybackQueue}"')::oid, pg_catalog.to_regclass('"{AsyncPlaybackCursor}"')::oid""";

    private static string AsyncPlaybackEnqueueBody => ("\n" + $"""
        BEGIN
            INSERT INTO "{AsyncPlaybackQueue}" ("Partition", "Position", "Actor", "FirstSequence", "LastSequence")
            VALUES (NEW."Partition", NEW."Position", NEW."Actor", NEW."FirstSequence", NEW."LastSequence");
            RETURN NULL;
        END
        """ + "\n").ReplaceLineEndings("\n");

    private static string AsyncPlaybackProjectorBody => PostgresPlaybackProjectorBody(descendants: true)
        .Replace("NEW.", "entry.", StringComparison.Ordinal)
        .Replace("RETURN NULL;", "RETURN;", StringComparison.Ordinal);

    private static string AsyncPlaybackBatchBody => ("\n" + $"""
        DECLARE
            entry "{SequencedJournalName}"%ROWTYPE;
            projected integer := 0;
        BEGIN
            IF take_count IS NULL OR take_count NOT BETWEEN 1 AND 100 THEN
                RAISE EXCEPTION 'Playback batch size must be between 1 and 100' USING ERRCODE = '22023';
            END IF;
            IF NOT pg_catalog.pg_try_advisory_xact_lock(145822761, requested_partition) THEN
                RETURN 0;
            END IF;
            FOR entry IN
                SELECT source.* FROM "{AsyncPlaybackQueue}" pending
                JOIN "{SequencedJournalName}" source USING ("Partition", "Position")
                WHERE pending."Partition" = requested_partition
                ORDER BY pending."Position" LIMIT take_count FOR KEY SHARE OF source
            LOOP
                PERFORM {AsyncPlaybackProjector}(entry);
                IF NOT ({PostgresPlaybackAppendMatches(reuseObservations: true, decoded: null).Replace("NEW.", "entry.", StringComparison.Ordinal)}) THEN
                    RAISE EXCEPTION 'The retained Playback projection does not match its journal append' USING ERRCODE = '23514';
                END IF;
                INSERT INTO "{AsyncPlaybackCursor}" AS cursor_row ("Partition", "Position")
                VALUES (entry."Partition", entry."Position")
                ON CONFLICT ("Partition") DO UPDATE SET "Position" = excluded."Position"
                WHERE cursor_row."Position" < excluded."Position";
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Playback cursor would move backwards' USING ERRCODE = '23514';
                END IF;
                DELETE FROM "{AsyncPlaybackQueue}"
                WHERE "Partition" = entry."Partition" AND "Position" = entry."Position";
                projected := projected + 1;
            END LOOP;
            RETURN projected;
        END
        """ + "\n").ReplaceLineEndings("\n");

    private static string PostgresAsyncPlaybackDefinitions => $"""
        CREATE TABLE "{AsyncPlaybackQueue}" (
            "Partition" integer NOT NULL, "Position" bigint NOT NULL, "Actor" text COLLATE "C" NOT NULL,
            "FirstSequence" bigint NOT NULL, "LastSequence" bigint NOT NULL,
            PRIMARY KEY ("Partition", "Position"),
            FOREIGN KEY ("Partition", "Position") REFERENCES "{SequencedJournalName}" ("Partition", "Position") ON DELETE CASCADE
        );
        CREATE INDEX kernel_playback_pending_actor ON "{AsyncPlaybackQueue}" ("Partition", "Actor", "FirstSequence");
        CREATE TABLE "{AsyncPlaybackCursor}" ("Partition" integer PRIMARY KEY, "Position" bigint NOT NULL);
        CREATE FUNCTION {AsyncPlaybackProjector}(entry "{SequencedJournalName}") RETURNS void LANGUAGE plpgsql
            AS $fn${AsyncPlaybackProjectorBody}$fn$;
        CREATE FUNCTION {AsyncPlaybackBatch}(requested_partition integer, take_count integer) RETURNS integer LANGUAGE plpgsql
            AS $fn${AsyncPlaybackBatchBody}$fn$;
        """;

    private static readonly Lazy<string> AsyncPlaybackEnqueueDigest = new(() => PostgresPlaybackDigest(AsyncPlaybackEnqueueBody));
    private static readonly Lazy<string> AsyncPlaybackProjectorDigest = new(() => PostgresPlaybackDigest(AsyncPlaybackProjectorBody));
    private static readonly Lazy<string> AsyncPlaybackBatchDigest = new(() => PostgresPlaybackDigest(AsyncPlaybackBatchBody));

    private static string PostgresAsyncPlaybackReady => $"""
        AND pg_catalog.encode(pg_catalog.sha256(pg_catalog.convert_to(implementation.prosrc, 'UTF8')), 'hex')
            = '{AsyncPlaybackEnqueueDigest.Value}'
        AND (SELECT count(*) FROM pg_catalog.pg_class source
            WHERE source.oid IN (pg_catalog.to_regclass('"{AsyncPlaybackQueue}"'), pg_catalog.to_regclass('"{AsyncPlaybackCursor}"'))
                AND source.relnamespace = format.relnamespace AND source.relkind = 'r') = 2
        AND (SELECT count(*) FROM pg_catalog.pg_proc worker
            WHERE worker.pronamespace = format.relnamespace AND NOT worker.prosecdef AND worker.proconfig IS NULL
                AND (worker.proname = '{AsyncPlaybackProjector}' AND worker.pronargs = 1
                    AND pg_catalog.encode(pg_catalog.sha256(pg_catalog.convert_to(worker.prosrc, 'UTF8')), 'hex') = '{AsyncPlaybackProjectorDigest.Value}'
                 OR worker.proname = '{AsyncPlaybackBatch}' AND worker.pronargs = 2
                    AND pg_catalog.encode(pg_catalog.sha256(pg_catalog.convert_to(worker.prosrc, 'UTF8')), 'hex') = '{AsyncPlaybackBatchDigest.Value}')) = 2
        """;
}
