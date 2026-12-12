using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootWorkerStatements
{
    // Only PostgreSQL profiles with the private body column can have split historical event payloads.
    // CASE avoids inspecting row content except for the single shared numeric event slot.
    internal override string SplitEventPayload =>
        $"""CASE WHEN m."InboxScope" = {RootSelfScope} AND m."EventMatch" IS NOT NULL THEN to_jsonb(m)->>'FoundationSelfContent' IS NOT NULL ELSE FALSE END""";

    internal override string NoSplitEventPayload => "false";

    // The owned partitions of the PostgreSQL poll and their epochs, two array parameters ({0} and {1}) for one partition
    // as for an owned set. So every owner's poll is one statement text, which Npgsql prepares once per connection: with
    // the sets written into the text, each owner's poll was its own statement, rarely prepared, and nearly every poll
    // was planned again (7.5 ms each against 0.2 ms of execution; #6485).
    private const string PostgresPollPartitions = "{0}::integer[], {1}::bigint[]";

    // #6485: on PostgreSQL profiles with the due-backlog index, the rows the poll reads grow with its page, the due rows it
    // skips (seen this epoch or filtered out) and its targets' earlier pending rows, not with the due backlog: sorting every due row by Seq filtered
    // and sorted the whole backlog on each poll, and behind 200,000 due timers each poll took seconds. The poll first picks
    // the targets to read. Rows sent without a delay (Due 0) pick theirs first in, first out by Seq across the owned set
    // (PARTITIONS.md, fairness); delayed rows that have come due pick theirs per owned partition in due order on
    // IX_Messages_Partition_Due, from a random start partition so a backlog in one does not keep the others waiting, and
    // the reads stop once a page of rows is found. Each picked target then gives its due rows in Seq order on
    // IX_Messages_Partition_Target_Seq, so a target's rows in a page are a Seq prefix of its due rows, as the settled read
    // of its turn requires, and its earliest due row is always among them. The page comes back in Seq order.
    internal override string SetPoll(string clock, string messages, string inputs, string columns, string pageColumns) => $"""
         WITH owned AS MATERIALIZED (
             SELECT f.p, f.e, f.o FROM unnest({PostgresPollPartitions}) WITH ORDINALITY AS f(p, e, o)),
         start AS MATERIALIZED (SELECT 1 + floor(random() * (SELECT count(*) FROM owned))::bigint AS k),
         t AS NOT MATERIALIZED (SELECT {clock} AS now),
         due AS MATERIALIZED (
             (SELECT m."Partition" AS p, m."Target" AS target
              FROM t, owned o, {messages}
              WHERE m."Partition" = o.p AND m."Seen" < o.e AND m."Done" = false AND m."Due" <= 0 {inputs}
              ORDER BY m."Seq" LIMIT {"{3}"})
             UNION ALL
             (SELECT timers.* FROM t, (SELECT owned.p, owned.e FROM owned, start ORDER BY owned.o < start.k, owned.o) f
              CROSS JOIN LATERAL (
                  SELECT m."Partition" AS p, m."Target" AS target
                  FROM {messages}
                  WHERE m."Partition" = f.p AND m."Seen" < f.e AND m."Done" = false AND m."Due" > 0 AND m."Due" <= t.now + {"{2}"} {inputs}
                  ORDER BY m."Due" LIMIT {"{3}"}) timers
              LIMIT {"{3}"})),
         page AS (
             SELECT found.* FROM (SELECT DISTINCT p, target FROM due) d JOIN owned o ON o.p = d.p
             CROSS JOIN LATERAL (
                 SELECT {columns}
                 FROM t, {messages}
                 WHERE m."Partition" = d.p AND m."Target" = d.target AND m."Seen" < o.e AND m."Done" = false
                     AND m."Due" <= t.now + {"{2}"} {inputs}
                 ORDER BY m."Seq" LIMIT {"{3}"}) found
             ORDER BY found."Seq" LIMIT {"{3}"})
         SELECT t.now AS "Now", {pageColumns}
         FROM t LEFT JOIN page ON TRUE
         ORDER BY page."Seq"
         """;
}
