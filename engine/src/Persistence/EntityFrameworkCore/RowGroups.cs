using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The rows a commit has gathered, written when flushed in a fixed order (<see cref="Kind"/>: per table deletes, then
/// updates, then inserts, as EF's SaveChanges ordered them; Instances, then Messages, Journal and Subscriptions). The rows
/// of one kind are one statement over one row set (<see cref="CommitDialect.Set"/>), checked to affect as many rows as the
/// set has where the statement has a count, or, up to the dialect's small-set threshold, plain statements (<see cref="Plain"/>).
/// So a flush of n new instances is three statements, not 3n, the order of turns in the batch does not change the
/// statements, and above the threshold the text does not depend on how many rows each kind has.
/// </summary>
internal sealed class RowGroups(CommitDialect dialect, IModel model)
{
    /// <summary>The order statements are written in.</summary>
    public enum Kind { InstanceDelete, InstanceUpdate, InstanceInsert, MessageConsume, MessageDone, MessageHeld, MessageSeen, MessageTrial, MessageInsert, JournalInsert, Subscribe, Unsubscribe, UnsubscribeAll, JournalDelete }

    private static readonly string[] InstanceColumns = ["Id", "Partition", "Model", "Definition", "Status", "State", "Jobs", "CustomHandles", "Revision", "Parent", "Fault", "History", "Suspended", "Children", "StateVersion", "Retired", "NextJobGeneration"];
    private static readonly string[] MessageColumns = ["InboxScope", "Id", "Partition", "Target", "Kind", "Payload", "Sender", "Start", "Due", "Seen", "Attempts", "Trial", "KeepUntil", "Done", "ReplyTo", "JobGeneration", "EventMatch"];

    // Matched: keys of event deliveries (EventMatch is not null), a set of their own, so each set's predicate is fixed.
    private readonly SortedDictionary<(Kind Kind, bool Matched), List<object?[]>> _rows = [];

    private List<object?[]> Of(Kind kind, bool matched) => _rows.TryGetValue((kind, matched), out var rows) ? rows : _rows[(kind, matched)] = [];

    /// <summary>A row of <paramref name="kind"/>, its values in the order of the kind's columns.</summary>
    public void Add(Kind kind, params object?[] row) => Of(kind, false).Add(row);

    /// <summary>A key of a delete or mark of a message that is an event delivery: its EventMatch is the last value.</summary>
    public void AddMatched(Kind kind, params object?[] row) => Of(kind, true).Add(row);

    private SetColumn C<TEntity>(string column, string? name = null) =>
        new(name ?? column, model.FindEntityType(typeof(TEntity))!.FindProperty(column)!);

    private SetColumn[] Of<TEntity>(IEnumerable<string> columns) => [.. columns.Select(column => C<TEntity>(column))];

    private static string Names(IEnumerable<SetColumn> columns) => string.Join(", ", columns.Select(c => $"\"{c.Name}\""));
    private static string Refs(IEnumerable<SetColumn> columns) => string.Join(", ", columns.Select(c => c.Ref("s")));

    /// <summary>
    /// The stored row an update may replace, as part of its WHERE: a retired run stays retired, only an ended run retires and
    /// it keeps its status, and a live run's job counter never moves backwards. A refused row is a count that does not match.
    /// Only the checkpoint writer changes a workflow of a tenant.
    /// </summary>
    private string Allowed(string stored, string retired, string status, string counter) =>
        $"""{stored}"Retired" <> {dialect.True} AND {stored}"Reference" IS NULL AND ({retired} = {dialect.True} AND {stored}"Status" <> {(int)InstanceStatus.Running} AND {stored}"Status" = {status} OR {retired} <> {dialect.True} AND ({stored}"NextJobGeneration" IS NULL OR {stored}"NextJobGeneration" <= {counter}))""";

    /// <summary>Writes everything gathered to <paramref name="c"/>; <paramref name="bound"/> and <paramref name="epoch"/> are an owned set's bound and a mark's epoch.</summary>
    public void Flush(OwnedCommand c, Func<string> bound, Func<string> epoch)
    {
        foreach (var ((kind, matched), rows) in _rows)
        {
            if (Plain(c, kind, matched, rows, bound, epoch)) continue;
            string Source(SetColumn[] columns) => dialect.Set(c, "s", columns, rows);
            // An insert's rows: up to the dialect's VALUES rows a plain VALUES list of exactly the rows, which a database plans
            // and runs for less than a SELECT from a derived table; above it a SELECT from the row set. In send order either way;
            // extra is the store-assigned seq of a row's place (SQLite).
            string InsertRows(SetColumn[] columns, bool ordered, Func<string, string?>? extra = null) => rows.Count <= dialect.ValuesRows
                ? "VALUES " + string.Join(", ", rows.Select((row, r) => "(" + string.Join(", ", columns.Select((column, i) => c.P(column.Column, row[i])))
                    + (extra is null ? "" : ", " + extra((r + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))) + ")"))
                : $"SELECT {Refs(columns)}{(extra is null ? "" : ", " + extra("s.\"ord\""))} FROM {Source(columns)}{(ordered ? " ORDER BY s.\"ord\"" : "")}";
            switch (kind)
            {
                case Kind.InstanceDelete:
                    dialect.Checked(c, dialect.DeleteJoin("elsa_engine_actor", Source([C<InstanceEntity>("Id"), C<InstanceEntity>("Revision")]),
                        $"""t."Id" = s."vId" AND t."Revision" = s."vRevision" AND t."Reference" IS NULL"""), rows.Count);
                    break;
                case Kind.InstanceUpdate:
                {
                    var columns = Of<InstanceEntity>(InstanceColumns);
                    var source = Source([.. columns, C<InstanceEntity>("Revision", "Expected")]);
                    dialect.Checked(c, dialect.UpdateJoin("elsa_engine_actor", [.. columns.Skip(1).Select(column => (column.Name, column.Ref("s")))], source,
                        $"""t."Id" = s."vId" AND t."Revision" = s."vExpected" AND {Allowed("t.", "s.\"vRetired\"", "s.\"vStatus\"", "s.\"vNextJobGeneration\"")}"""), rows.Count);
                    break;
                }
                case Kind.InstanceInsert:
                {
                    var columns = Of<InstanceEntity>(InstanceColumns);
                    dialect.Checked(c, $"""INSERT INTO "elsa_engine_actor" ({Names(columns)}) {InsertRows(columns, ordered: false)}""", rows.Count);
                    break;
                }
                case Kind.MessageInsert:
                {
                    var columns = Of<MessageEntity>(MessageColumns);
                    var seq = dialect.Seq("s.\"ord\"") is not null;
                    var keys = Of<MessageEntity>(["Id", "InboxScope"]);
                    var at = keys.Select(key => Array.FindIndex(columns, column => column.Name == key.Name)).ToArray();
                    dialect.InsertMessages(c, Names(columns) + (seq ? ", \"Seq\"" : ""), InsertRows(columns, ordered: true, seq ? dialect.Seq : null),
                        () => dialect.Set(c, "s", keys, [.. rows.Select(row => at.Select(i => row[i]).ToArray())]), Key("t"), rows.Count);
                    break;
                }
                case Kind.JournalInsert:
                {
                    SetColumn[] columns = [.. Of<JournalEntity>(["Partition", "Position", "Actor", "Revision", "Entries"]),
                        C<JournalEntity>("Revision", "Count"), C<JournalEntity>("Revision", "Bytes")];
                    dialect.Checked(c, EfStore.JournalRows(dialect, dialect.Set(c, "r", columns, rows)), rows.Count);
                    WritePlayback(c, rows);
                    break;
                }
                case Kind.Subscribe:
                    dialect.Free(c, dialect.SubscribeIfAbsent(Source(Of<SubscriptionEntity>(["Key", "Actor", "Wait", "Partition"]))));
                    break;
                case Kind.Unsubscribe:
                    dialect.Free(c, dialect.DeleteJoin("elsa_engine_subscription", Source(Of<SubscriptionEntity>(["Key", "Actor", "Wait", "Partition"])),
                        """t."Key" = s."vKey" AND t."Actor" = s."vActor" AND t."Wait" = s."vWait" AND t."Partition" = s."vPartition" """));
                    break;
                case Kind.UnsubscribeAll:
                    dialect.Free(c, dialect.DeleteJoin("elsa_engine_subscription", Source([C<SubscriptionEntity>("Actor")]), """t."Actor" = s."vActor" """));
                    break;
                case Kind.JournalDelete:
                    dialect.Free(c, dialect.DeleteJoin("elsa_engine_journal", Source([C<JournalEntity>("Partition"), C<JournalEntity>("Actor")]),
                        """t."Partition" = s."vPartition" AND t."Actor" = s."vActor" AND t."Revision" > 0"""));
                    break;
                default:
                {
                    // A delete or mark of messages by key: not done, and an event delivery's match where the key has one.
                    var keys = Of<MessageEntity>(["Id", "InboxScope"]);
                    var source = Source(matched ? [.. keys, C<MessageEntity>("EventMatch")] : keys);
                    var on = $"{Key("t")} AND t.\"Done\" = {dialect.False} AND " + (matched ? """t."EventMatch" = s."vEventMatch" """ : """t."EventMatch" IS NULL""")
                        + (kind == Kind.MessageHeld ? "" : bound());
                    dialect.Checked(c, kind switch
                    {
                        Kind.MessageConsume => dialect.DeleteJoin("elsa_engine_message", source, on),
                        Kind.MessageDone => dialect.UpdateJoin("elsa_engine_message", [("Done", dialect.True)], source, on),
                        Kind.MessageHeld => dialect.UpdateJoin("elsa_engine_message", [("Trial", "0")], source, on),
                        Kind.MessageSeen => dialect.UpdateJoin("elsa_engine_message", [("Seen", epoch())], source, on),
                        _ => dialect.UpdateJoin("elsa_engine_message", [("Seen", epoch()), ("Trial", epoch())], source, on),
                    }, rows.Count);
                    break;
                }
            }
        }
        _rows.Clear();
    }

    /// <summary>
    /// Up to the dialect's VALUES rows (<see cref="CommitDialect.ValuesRows"/>), a kind's rows are written as plain statements
    /// over parameters: one per row where a row is checked on its own (an instance update or delete); otherwise one statement with a list of exactly the rows (inserts, message keys, subscribes
    /// and deletes of waits, journal deletes). PostgreSQL and MySQL parse, plan and run these for less than a
    /// join with a derived table; their text depends on the row count only up to the threshold. False: write a row set.
    /// </summary>
    private bool Plain(OwnedCommand c, Kind kind, bool matched, List<object?[]> rows, Func<string> bound, Func<string> epoch)
    {
        if (!dialect.PlainSmallSets || rows.Count > dialect.ValuesRows) return false;
        string P(SetColumn column, object? value) => c.P(column.Column, value);
        string Tuple(SetColumn[] columns, object?[] row) => "(" + string.Join(", ", columns.Select((column, i) => P(column, row[i]))) + ")";
        var waitColumns = Of<SubscriptionEntity>(["Key", "Actor", "Wait", "Partition"]);
        switch (kind)
        {
            case Kind.InstanceDelete:
                foreach (var row in rows)
                    dialect.Checked(c, $"""DELETE FROM "elsa_engine_actor" WHERE "Id" = {P(C<InstanceEntity>("Id"), row[0])} AND "Revision" = {P(C<InstanceEntity>("Revision"), row[1])} AND "Reference" IS NULL""", 1);
                return true;
            case Kind.InstanceUpdate:
            {
                var columns = Of<InstanceEntity>(InstanceColumns);
                foreach (var row in rows)
                {
                    var set = string.Join(", ", columns.Skip(1).Select((column, i) => $"\"{column.Name}\" = {P(column, row[i + 1])}"));
                    string Value(string name) { var i = Array.IndexOf(InstanceColumns, name); return P(columns[i], row[i]); }
                    dialect.Checked(c, $"""UPDATE "elsa_engine_actor" SET {set} WHERE "Id" = {P(columns[0], row[0])} AND "Revision" = {P(C<InstanceEntity>("Revision"), row[columns.Length])} AND {Allowed("", Value("Retired"), Value("Status"), Value("NextJobGeneration"))}""", 1);
                }
                return true;
            }
            case Kind.InstanceInsert or Kind.MessageInsert or Kind.JournalInsert:
                return false;       // the insert's VALUES list (InsertRows) or the journal's set
            case Kind.Subscribe:
                dialect.Free(c, dialect.SubscribeRows(string.Join(", ", rows.Select(row => Tuple(waitColumns, row)))));
                return true;
            case Kind.Unsubscribe:
                dialect.Free(c, $"""DELETE FROM "elsa_engine_subscription" WHERE ("Key", "Actor", "Wait", "Partition") IN {dialect.TupleList(rows.Select(row => Tuple(waitColumns, row)))}""");
                return true;
            case Kind.UnsubscribeAll:
                dialect.Free(c, $"""DELETE FROM "elsa_engine_subscription" WHERE "Actor" IN ({string.Join(", ", rows.Select(row => P(C<SubscriptionEntity>("Actor"), row[0])))})""");
                return true;
            case Kind.JournalDelete:
            {
                SetColumn[] columns = [C<JournalEntity>("Partition"), C<JournalEntity>("Actor")];
                dialect.Free(c, $"""DELETE FROM "elsa_engine_journal" WHERE ("Partition", "Actor") IN {dialect.TupleList(rows.Select(row => Tuple(columns, row)))} AND "Revision" > 0""");
                return true;
            }
            default:
            {
                // A delete or mark of messages by key, as in RowGroups' set form: not done, the event delivery's match or none.
                var keys = Of<MessageEntity>(["Id", "InboxScope"]);
                var where = kind == Kind.MessageHeld ? "" : bound();
                string Action() => kind switch
                {
                    Kind.MessageConsume => "DELETE FROM \"elsa_engine_message\" AS t",
                    Kind.MessageDone => $"UPDATE \"elsa_engine_message\" AS t SET \"Done\" = {dialect.True}",
                    Kind.MessageHeld => "UPDATE \"elsa_engine_message\" AS t SET \"Trial\" = 0",
                    Kind.MessageSeen => $"UPDATE \"elsa_engine_message\" AS t SET \"Seen\" = {epoch()}",
                    _ => $"UPDATE \"elsa_engine_message\" AS t SET \"Seen\" = {epoch()}, \"Trial\" = {epoch()}",
                };
                // One statement for the kind's keys, checked to touch as many rows as it names, as the row set is: a key named
                // twice falls short of its count. An event delivery's key carries its match in the tuple.
                SetColumn[] tuple = matched ? [.. keys, C<MessageEntity>("EventMatch")] : keys;
                dialect.Checked(c, $"""{Action()} WHERE t."Done" = {dialect.False}{(matched ? "" : " AND t.\"EventMatch\" IS NULL")} AND ({string.Join(", ", tuple.Select(key => $"t.\"{key.Name}\""))}) IN {dialect.TupleList(rows.Select(row => Tuple(tuple, row)))}{where}""", rows.Count);
                return true;
            }
        }
    }

    /// <summary>The Playback rows of the journal rows just appended, classified in the host (EfStore.RootHistoryWriter.cs).</summary>
    private void WritePlayback(OwnedCommand c, List<object?[]> journal)
    {
        var classified = journal.Select(row => EfStore.ClassifyPlayback((int)row[0]!, (long)row[1]!, (string)row[4]!)).ToArray();
        var candidates = classified.SelectMany(row => row.Candidates).ToArray();
        if (candidates.Length != 0)
        {
            SetColumn[] columns = [C<JournalEntity>("Partition"), C<JournalEntity>("Position"), C<JournalEntity>("Partition", "Slot"),
                C<JournalEntity>("Actor", "Activity"), C<JournalEntity>("Entries", "Observation"), C<JournalEntity>("Actor", "Parent")];
            object?[][] values = [.. candidates.Select(row => new object?[] { row.Partition, row.Position, row.Slot, row.Activity, row.Observation, row.Parent })];
            var source = dialect.Set(c, "f", columns, values);
            dialect.Free(c, EfStore.PlaybackRows(dialect, source));
            dialect.Free(c, EfStore.PlaybackScopeRowsFromWriter(dialect, source));
        }
        var invalid = classified.Where(row => row.Invalid is not null).Select(row => row.Invalid!).ToArray();
        if (invalid.Length != 0)
            dialect.Free(c, EfStore.PlaybackInvalidMarks(dialect.Set(c, "i",
                [C<JournalEntity>("Partition"), C<JournalEntity>("Position"), C<JournalEntity>("Partition", "Slot")],
                [.. invalid.Select(row => new object?[] { row.Partition, row.Position, row.Slot })])));
    }

    /// <summary>A message row <paramref name="alias"/> matched with its set row s by key.</summary>
    private static string Key(string alias) => $"{alias}.\"Id\" = s.\"vId\" AND {alias}.\"InboxScope\" = s.\"vInboxScope\"";
}
