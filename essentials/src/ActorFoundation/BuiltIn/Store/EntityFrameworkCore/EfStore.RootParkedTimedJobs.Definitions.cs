using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private static string ParkMembers(bool postgres, string actor) => postgres
        ? $"""jsonb_array_elements(({actor}."FoundationParkLiveJob")::jsonb) AS j(value)"""
        : $"""json_each({actor}."FoundationParkLiveJob") AS j""";

    private static string MemberGeneration(bool postgres) => postgres ? "CAST(j.value ->> 'Generation' AS bigint)" : "j.value ->> 'Generation'";

    private static string ParkedTimedJobsFootprint(KernelDb db, string actor, bool journaling)
    {
        var pg = db.Database.IsNpgsql();
        var members = ParkMembers(pg, actor);
        var live = $"""
            m."Partition" = {actor}."Partition" AND m."Target" = {actor}."Id" AND {IsLiveRootJob("m.")}
            """;
        var exact = $"""
            {ValidLiveRootJob("m.")} AND {ReferencesLiveJob("m", sameActor: true)}
            {(journaling ? "" : """AND m."Seen" = 0""")}
            """;
        var matches = $"""
            m."JobGeneration" = {MemberGeneration(pg)} AND (
                (m."Kind" = '{Kinds.Job}' AND m."Due" = 0 AND m."Id" = j.value ->> 'Ticket') OR
                (m."Kind" = '{Kinds.JobDeadline}' AND m."Due" > 0 AND m."Id" = j.value ->> 'Deadline') OR
                (m."Kind" = '{Kinds.JobFinished}' AND m."Due" = 0 AND m."Id" = j.value ->> 'Result'))
            """;
        return $"""
            (EXISTS (SELECT 1 FROM {members})
                AND NOT EXISTS (SELECT 1 FROM {members} WHERE (
                    SELECT (count(*) = 1 AND max(CASE WHEN m."Kind" = '{Kinds.JobFinished}' THEN 1 ELSE 0 END) = 1)
                        OR (count(*) = 2 AND count(DISTINCT m."Kind") = 2
                            AND max(CASE WHEN m."Kind" = '{Kinds.JobDeadline}' THEN m."Seq" END)
                              < max(CASE WHEN m."Kind" = '{Kinds.Job}' THEN m."Seq" END))
                    FROM "Messages" m WHERE {live} AND {exact} AND ({matches})) IS NOT TRUE)
                AND NOT EXISTS (SELECT 1 FROM "Messages" m WHERE {live}
                    AND NOT EXISTS (SELECT 1 FROM {members} WHERE {exact} AND ({matches}))))
            """;
    }

    private static string OpenTimedJobPark(string row) => $"""
        i."Id" = {row}."Target" AND i."Partition" = {row}."Partition" AND i."FoundationReference" IS NOT NULL
            AND i."Status" = 2 AND i."FoundationParkAt" IS NOT NULL AND NOT i."Retired"
        """;

    private static string ParkedTimedEnvelope(string row) => $"""
        ({IsLiveRootJob(row + ".")} AND EXISTS (SELECT 1 FROM "Instances" i WHERE {OpenTimedJobPark(row)}))
        """;

    private static string ParkedJobExchange(string first, bool postgres, string result = "NEW") => $"""
        SELECT {first} FROM "Instances" i CROSS JOIN {ParkMembers(postgres, "i")}
        WHERE {OpenTimedJobPark(result)} AND i."FoundationParkClearing" IS NULL AND i."FoundationParkJobResult" IS NULL
            AND {result}."Id" = j.value ->> 'Result' AND {result}."JobGeneration" = {MemberGeneration(postgres)}
            AND j.value ->> 'Ticket' IS NOT NULL AND j.value ->> 'Deadline' IS NOT NULL
        """;

    private static string AdmittedParkedResult(bool postgres) => $"""
        (NEW."Kind" = '{Kinds.JobFinished}' AND NEW."Due" = 0 AND {ValidLiveRootJob("NEW.")}
            AND {ReferencesLiveJob("NEW", sameActor: true)}
            AND EXISTS ({ParkedJobExchange("1", postgres)}
                AND (SELECT count(*) FROM "Messages" m
                    WHERE m."Target" = NEW."Target" AND m."Partition" = NEW."Partition"
                        AND m."JobGeneration" = NEW."JobGeneration" AND {IsLiveRootJob("m.")}
                        AND {ValidLiveRootJob("m.")} AND {ReferencesLiveJob("m", sameActor: true)}
                        AND ((m."Id" = j.value ->> 'Ticket' AND m."Kind" = '{Kinds.Job}' AND m."Due" = 0)
                            OR (m."Id" = j.value ->> 'Deadline' AND m."Kind" = '{Kinds.JobDeadline}' AND m."Due" > 0))) = 2))
        """;

    private static string ReplacedParkedInput(bool postgres) => $"""
        (OLD."Kind" IN ('{Kinds.Job}', '{Kinds.JobDeadline}') AND EXISTS (
            SELECT 1 FROM "Messages" r WHERE r."Partition" = OLD."Partition" AND r."Target" = OLD."Target"
                AND r."JobGeneration" = OLD."JobGeneration" AND {IsLiveRootJob("r.")}
                AND {ValidLiveRootJob("r.")} AND {ReferencesLiveJob("r", sameActor: true)}
                AND r."Kind" = '{Kinds.JobFinished}' AND r."Due" = 0
                AND EXISTS ({ParkedJobExchange("1", postgres, "r")}
                    AND OLD."Id" IN (j.value ->> 'Ticket', j.value ->> 'Deadline'))))
        """;

    private static string ExchangeParkedJobRows(bool postgres)
    {
        var ids = ParkedJobExchange("j.value ->> 'Ticket'", postgres) + " UNION ALL " +
            ParkedJobExchange("j.value ->> 'Deadline'", postgres);
        return $"""
            DELETE FROM "Messages" WHERE "InboxScope" = {RootTimedJobScope} AND "Target" = NEW."Target"
                AND "Partition" = NEW."Partition" AND "JobGeneration" = NEW."JobGeneration" AND "Id" IN ({ids});
            DELETE FROM "FoundationProtectedTimedJobs" WHERE "InboxScope" = {RootTimedJobScope}
                AND "Actor" = NEW."Target" AND "Id" IN ({ids});
            """;
    }

    private static string PostgresParkedTimedJobsGuards() => $"""
        CREATE TABLE IF NOT EXISTS "FoundationProtectedTimedJobs" ({LiveJobReferencesColumns("bigint")});
        CREATE INDEX IF NOT EXISTS "IX_FoundationProtectedTimedJobs_Actor" ON "FoundationProtectedTimedJobs" ("Actor");
        CREATE OR REPLACE FUNCTION kernel_preserve_parked_live_job() RETURNS trigger LANGUAGE plpgsql AS $fn$
        BEGIN
            IF TG_OP = 'DELETE' THEN
                IF NOT {ParkedTimedEnvelope("OLD")} OR {ReplacedParkedInput(true)} THEN RETURN OLD; END IF;
            ELSIF TG_OP = 'INSERT' THEN
                IF NEW."InboxScope" = {RootTimedJobScope} THEN
                    PERFORM 1 FROM "Instances" i WHERE i."Id" = NEW."Target" AND i."Partition" = NEW."Partition" FOR SHARE OF i;
                END IF;
                IF {ParkedTimedEnvelope("NEW")} THEN
                    IF {AdmittedParkedResult(true)} THEN RETURN NEW; END IF;
                ELSIF NOT {ReferencesLiveJob("NEW")} THEN RETURN NEW;
                END IF;
            ELSIF NOT {ParkedTimedEnvelope("OLD")} AND NOT {ParkedTimedEnvelope("NEW")}
                AND NOT {ReferencesLiveJob("OLD")} AND NOT {ReferencesLiveJob("NEW")} THEN
                RETURN NEW;
            END IF;
            RAISE EXCEPTION '{ParkedLiveJobRefusal}' USING ERRCODE = '23514';
        END
        $fn$;
        CREATE OR REPLACE TRIGGER kernel_preserve_parked_live_job
        BEFORE INSERT OR DELETE OR UPDATE OF {LiveJobEnvelopeColumns} ON "Messages"
        FOR EACH ROW EXECUTE FUNCTION kernel_preserve_parked_live_job();
        CREATE OR REPLACE FUNCTION kernel_exchange_parked_timed_job() RETURNS trigger LANGUAGE plpgsql AS $fn$
        BEGIN
            IF {ParkedTimedEnvelope("NEW")} THEN
                {ExchangeParkedJobRows(true)}
            END IF;
            RETURN NULL;
        END
        $fn$;
        CREATE OR REPLACE TRIGGER kernel_exchange_parked_timed_job
        AFTER INSERT ON "Messages" FOR EACH ROW
        WHEN (NEW."InboxScope" = {RootTimedJobScope} AND NEW."Kind" = '{Kinds.JobFinished}')
        EXECUTE FUNCTION kernel_exchange_parked_timed_job();
        """;

    private static IEnumerable<SqliteDefinition> SqliteParkedTimedJobsGuards()
    {
        yield return Guard("insert", "INSERT", $"""
            ({ParkedTimedEnvelope("NEW")} OR {ReferencesLiveJob("NEW")}) AND NOT {AdmittedParkedResult(false)}
            """);
        yield return Guard("delete", "DELETE", $"{ParkedTimedEnvelope("OLD")} AND NOT {ReplacedParkedInput(false)}");
        yield return Guard("update", "UPDATE OF " + LiveJobEnvelopeColumns, $"""
            {ParkedTimedEnvelope("OLD")} OR {ParkedTimedEnvelope("NEW")} OR {ReferencesLiveJob("OLD")} OR {ReferencesLiveJob("NEW")}
            """);
        yield return new("trigger", "kernel_exchange_parked_timed_job", "Messages", $"""
            CREATE TRIGGER kernel_exchange_parked_timed_job AFTER INSERT ON "Messages"
            WHEN NEW."InboxScope" = {RootTimedJobScope} AND NEW."Kind" = '{Kinds.JobFinished}' AND {ParkedTimedEnvelope("NEW")}
            BEGIN {ExchangeParkedJobRows(false)} END
            """);

        static SqliteDefinition Guard(string suffix, string operation, string condition)
        {
            var name = "kernel_preserve_parked_live_job_" + suffix;
            return new("trigger", name, "Messages", $"""
                CREATE TRIGGER {name} BEFORE {operation} ON "Messages"
                WHEN {condition}
                BEGIN SELECT RAISE(ABORT, '{ParkedLiveJobRefusal}'); END
                """);
        }
    }
}
