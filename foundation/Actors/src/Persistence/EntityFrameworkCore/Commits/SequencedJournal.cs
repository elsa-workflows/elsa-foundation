using System.Text.Json;
namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>How a commit appends to the journal, in which every entry of an actor has its sequence number.</summary>
internal static class SequencedJournal
{
    /// <summary>
    /// Appends the journal rows of <paramref name="rows"/>, a derived table <c>r</c> with "vPartition", "vPosition",
    /// "vActor", "vRevision", "vEntries", "vCount" (<see cref="EntryCount"/>) and "vBytes" (<see cref="EntryBytes"/>). A row's entries
    /// take the actor's next sequence numbers. A statement holds at most one row of an actor: a batch changes an actor once
    /// (StoreBatchRules).
    /// </summary>
    internal static string InsertStatement(CommitDialect dialect, string rows) => $"""
        INSERT INTO "elsa_engine_journal" ("Partition", "Position", "Actor", "Revision", "Entries",
            "FirstSequence", "LastSequence", "EntryBytes", "RecordedAt")
        SELECT a."vPartition", a."vPosition", a."vActor", a."vRevision", a."vEntries", a."Last" + 1, a."Last" + a."vCount", a."vBytes", {dialect.Now}
        FROM (
            SELECT r.*, coalesce({dialect.Last("""
                prior."LastSequence" FROM "elsa_engine_journal" prior
                WHERE prior."Partition" = r."vPartition" AND prior."Actor" = r."vActor" AND prior."LastSequence" IS NOT NULL
                """, "prior.\"LastSequence\"")}, 0) AS "Last"
            FROM {rows}
        ) a
        ORDER BY a."vPartition", a."vPosition"
        """;

    /// <summary>The entries a journal row holds in the sequenced journal: a JSON array's length, at least one; one for any other value.</summary>
    /// <remarks>Nesting is not limited (the databases' own json accepted any depth); invalid JSON is refused as a store format error.</remarks>
    internal static long EntryCount(string entries)
    {
        try { return Count(); }
        catch (JsonException error) { throw new StoreFormatException("A journal row holds invalid JSON.", error); }

        long Count()
        {
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(entries), new JsonReaderOptions { MaxDepth = int.MaxValue });
            if (!reader.Read()) throw new StoreFormatException("A journal row holds no JSON value.");
            if (reader.TokenType != JsonTokenType.StartArray)
            {
                reader.Skip();
                if (reader.Read()) throw new StoreFormatException("A journal row holds more than one JSON value.");
                return 1;
            }
            var count = 0L;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                count++;
                reader.Skip();
            }
            if (reader.TokenType != JsonTokenType.EndArray || reader.Read()) throw new StoreFormatException("A journal row holds invalid JSON.");
            return Math.Max(count, 1);
        }
    }

    /// <summary>The size of a journal row's entries in UTF-8, as the databases store them.</summary>
    internal static long EntryBytes(string entries) => System.Text.Encoding.UTF8.GetByteCount(entries);
}
