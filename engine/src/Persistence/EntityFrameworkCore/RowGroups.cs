using Microsoft.EntityFrameworkCore.Metadata;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The rows a commit has gathered, written when flushed in a fixed order (<see cref="Kind"/>: per table deletes, then
/// updates, then inserts, as EF's SaveChanges ordered them; Instances, then Messages, Journal and Subscriptions). The rows
/// of one kind are one statement over one row set (<see cref="CommitDialect.Set"/>), checked to affect as many rows as the
/// set has where the statement has a count. So a flush of n new instances is three statements, not 3n, and the order of
/// turns in the batch does not change the statements.
/// </summary>
internal sealed class RowGroups(CommitDialect dialect, IModel model)
{
    /// <summary>The order statements are written in.</summary>
    public enum Kind { InstanceDelete, InstanceUpdate, InstanceInsert, MessageConsume, MessageDone, MessageHeld, MessageSeen, MessageTrial, MessageInsert, JournalInsert, Subscribe, Unsubscribe, UnsubscribeAll, JournalDelete }

    // An actor and a message have all columns of the model, but the database or the dialect numbers the messages.
    private readonly SetColumn[] _actor = All<InstanceEntity>(model);
    private readonly SetColumn[] _message = [.. All<MessageEntity>(model).Where(column => column.Name != nameof(MessageEntity.Seq))];

    // Matched: keys of event deliveries (EventMatch is not null), a set of their own, so each set's predicate is fixed.
    private readonly SortedDictionary<(Kind Kind, bool Matched), List<object?[]>> _rows = [];

    private List<object?[]> Of(Kind kind, bool matched) => _rows.TryGetValue((kind, matched), out var rows) ? rows : _rows[(kind, matched)] = [];

    /// <summary>A row of <paramref name="kind"/>, its values in the order of the kind's columns.</summary>
    public void Add(Kind kind, params object?[] row) => Of(kind, false).Add(row);

    public void Insert(InstanceEntity actor) => Add(Kind.InstanceInsert, Values(_actor, actor));

    /// <summary>Replaces the row of <paramref name="actor"/> while it has the revision <paramref name="expected"/>.</summary>
    public void Update(InstanceEntity actor, long expected) => Add(Kind.InstanceUpdate, [.. Values(_actor, actor), expected]);

    public void Insert(MessageEntity message) => Add(Kind.MessageInsert, Values(_message, message));

    private static object?[] Values(SetColumn[] columns, object row) => [.. columns.Select(column => column.Column.GetGetter().GetClrValue(row))];

    /// <summary>A key of a delete or mark of a message that is an event delivery: its EventMatch is the last value.</summary>
    public void AddMatched(Kind kind, params object?[] row) => Of(kind, true).Add(row);

    private SetColumn C<TEntity>(string column, string? name = null) =>
        new(name ?? column, model.FindEntityType(typeof(TEntity))!.FindProperty(column)!);

    private SetColumn[] Of<TEntity>(params string[] columns) => [.. columns.Select(column => C<TEntity>(column))];

    private static SetColumn[] All<TEntity>(IModel model) =>
        [.. model.FindEntityType(typeof(TEntity))!.GetProperties().Select(property => new SetColumn(property.Name, property))];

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
                    dialect.Checked(c, dialect.DeleteJoin("elsa_engine_actor", Source(Of<InstanceEntity>("Id", "Revision")),
                        $"""t."Id" = s."vId" AND t."Revision" = s."vRevision" AND t."Reference" IS NULL"""), rows.Count);
                    break;
                case Kind.InstanceUpdate:
                {
                    var source = Source([.. _actor, C<InstanceEntity>("Revision", "Expected")]);
                    dialect.Checked(c, dialect.UpdateJoin("elsa_engine_actor", [.. _actor.Where(column => column.Name != nameof(InstanceEntity.Id)).Select(column => (column.Name, column.Ref("s")))], source,
                        $"""t."Id" = s."vId" AND t."Revision" = s."vExpected" AND {Allowed("t.", "s.\"vRetired\"", "s.\"vStatus\"", "s.\"vNextJobGeneration\"")}"""), rows.Count);
                    break;
                }
                case Kind.InstanceInsert:
                    dialect.Checked(c, $"""INSERT INTO "elsa_engine_actor" ({Names(_actor)}) {InsertRows(_actor, ordered: false)}""", rows.Count);
                    break;
                case Kind.MessageInsert:
                {
                    var seq = dialect.Seq("s.\"ord\"") is not null;
                    var keys = Of<MessageEntity>("Id", "InboxScope");
                    var at = keys.Select(key => Array.FindIndex(_message, column => column.Name == key.Name)).ToArray();
                    dialect.InsertMessages(c, Names(_message) + (seq ? ", \"Seq\"" : ""), InsertRows(_message, ordered: true, seq ? dialect.Seq : null),
                        () => dialect.Set(c, "s", keys, [.. rows.Select(row => at.Select(i => row[i]).ToArray())]), Key("t"), rows.Count);
                    break;
                }
                case Kind.JournalInsert:
                {
                    SetColumn[] columns = [.. Of<JournalEntity>("Partition", "Position", "Actor", "Revision", "Entries"),
                        C<JournalEntity>("Revision", "Count"), C<JournalEntity>("Revision", "Bytes")];
                    dialect.Checked(c, EfStore.JournalRows(dialect, dialect.Set(c, "r", columns, rows)), rows.Count);
                    WritePlayback(c, rows);
                    break;
                }
                case Kind.Subscribe:
                    dialect.Free(c, dialect.SubscribeIfAbsent(Source(Of<SubscriptionEntity>("Key", "Actor", "Wait", "Partition"))));
                    break;
                case Kind.Unsubscribe:
                    dialect.Free(c, dialect.DeleteJoin("elsa_engine_subscription", Source(Of<SubscriptionEntity>("Key", "Actor", "Wait", "Partition")),
                        """t."Key" = s."vKey" AND t."Actor" = s."vActor" AND t."Wait" = s."vWait" AND t."Partition" = s."vPartition" """));
                    break;
                case Kind.UnsubscribeAll:
                    dialect.Free(c, dialect.DeleteJoin("elsa_engine_subscription", Source(Of<SubscriptionEntity>("Actor")), """t."Actor" = s."vActor" """));
                    break;
                case Kind.JournalDelete:
                    dialect.Free(c, dialect.DeleteJoin("elsa_engine_journal", Source(Of<JournalEntity>("Partition", "Actor")),
                        """t."Partition" = s."vPartition" AND t."Actor" = s."vActor" AND t."Revision" > 0"""));
                    break;
                default:
                {
                    // A delete or mark of messages by key: not done, and an event delivery's match where the key has one.
                    var keys = Of<MessageEntity>("Id", "InboxScope");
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
