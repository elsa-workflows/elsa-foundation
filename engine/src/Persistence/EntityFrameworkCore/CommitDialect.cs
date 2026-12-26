using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Which code writes the commit: Entity Framework's SaveChanges, or the store's own SQL.</summary>
public enum CommitSql { EntityFramework, Owned }

/// <summary>One fence row of a commit: the virtual partition, what the owner believes, and where the position moves.</summary>
public sealed record FenceRow(int Id, long Epoch, long Position, long NewPosition)
{
    internal int? Backlog { get; init; }
}

/// <summary>What one result set of an owned command must say: nothing, a row count, the fence's count and time, or seqs.</summary>
internal enum Expect { Skip, Count, Fence, Seq }

/// <summary>
/// One command of the owned commit: statements, parameters and what each result set must say. A dialect appends to it;
/// <see cref="EfStore"/> runs it through EF's relational command (so the store's interceptors and the transaction apply)
/// and reads the result sets in order.
/// </summary>
/// <remarks>
/// Every value is a parameter, so the text never depends on values. The rows of one kind are one row set (one JSON
/// parameter, <see cref="CommitDialect.Set"/>), whose text does not depend on the row count either; up to a measured
/// number of rows per engine (<see cref="CommitDialect.ValuesRows"/>) they are plain statements instead, whose text does,
/// within that small range. An engine that compiles a statement per distinct text (SQL Server, which always uses row sets)
/// then reuses a few plans for every commit.
/// A parameter's name is a placeholder until <see cref="Render"/> numbers the parameters in the order they appear in the
/// text: the rows of a group are gathered turn by turn, so a number taken when the value was added would depend on how
/// the turns' rows interleave, and with it the text.
/// </remarks>
internal sealed class OwnedCommand(CommitDialect dialect, IModel model)
{
    public readonly System.Text.StringBuilder Text = new();
    public readonly List<(string Name, object? Value, RelationalTypeMapping Mapping)> Parameters = [];
    public readonly List<(Expect Kind, int Count)> Results = [];
    public bool HasFence;
    private readonly Dictionary<string, string> _shared = new(StringComparer.Ordinal);

    private static readonly System.Text.RegularExpressions.Regex Placeholders = new("@\\u001f([0-9]+)\\u001f",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>A parameter typed as the column it is compared with or written to.</summary>
    public string P(IProperty column, object? value)
    {
        var name = "@\u001f" + Parameters.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\u001f";
        Parameters.Add((name, value, column.GetRelationalTypeMapping()));
        return name;
    }

    /// <summary>A parameter typed as <paramref name="column"/> of <typeparamref name="TEntity"/>.</summary>
    public string P<TEntity>(string column, object? value) => P(Column<TEntity>(column), value);

    /// <summary>Column <paramref name="column"/> of <typeparamref name="TEntity"/> in the engine model.</summary>
    public IProperty Column<TEntity>(string column) => model.FindEntityType(typeof(TEntity))?.FindProperty(column)
        ?? throw new InvalidOperationException($"The engine model has no column {typeof(TEntity).Name}.{column}.");

    /// <summary>Opens every owned commit command, so a plan cache or a statement log shows which commands are the commit's.</summary>
    public const string Marker = "/* engine owned commit */\n";

    /// <summary>A text built once per command, such as a list of parameters several statements of the command share.</summary>
    public string Shared(string key, Func<string> make) => _shared.TryGetValue(key, out var text) ? text : _shared[key] = make();

    /// <summary>The command, ready to run on the connection and the transaction of <paramref name="db"/>.</summary>
    public (IRelationalCommand Command, RelationalCommandParameterObject Parameters) Build(EngineDb db)
    {
        var (text, parameters) = Render(dialect.Prelude);
        var builder = db.GetService<IRelationalCommandBuilderFactory>().Create().Append(text);
        var values = new Dictionary<string, object?>();
        foreach (var (name, value, mapping) in parameters)
        {
            builder.AddParameter(name, name, mapping, value is null);
            values[name] = value;
        }
        return (builder.Build(), new(db.GetService<IRelationalConnection>(), values, null, db, db.GetService<IRelationalCommandDiagnosticsLogger>()));
    }

    /// <summary>The command's text after <paramref name="prelude"/>, with its parameters named @p0, @p1, ... in order of appearance.</summary>
    public (string Text, List<(string Name, object? Value, RelationalTypeMapping Mapping)> Parameters) Render(string prelude)
    {
        var renamed = new Dictionary<int, string>();
        var ordered = new List<(string Name, object? Value, RelationalTypeMapping Mapping)>();
        var text = Placeholders.Replace(Text.ToString(), match =>
        {
            var index = int.Parse(match.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture);
            if (renamed.TryGetValue(index, out var name)) return name;
            name = renamed[index] = "@p" + ordered.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var (_, value, mapping) = Parameters[index];
            ordered.Add((name, value, mapping));
            return name;
        });
        return (prelude + Marker + text, ordered);
    }

    /// <summary>A statement that yields no result set the reader must step over.</summary>
    public void Statement(string sql) => Text.Append(dialect.Quote(sql)).Append(";\n");

    /// <summary>A statement that yields one result set, read as <paramref name="expect"/> says (<see cref="Expect.Skip"/>: stepped over).</summary>
    public void Statement(string sql, Expect expect, int count = 0)
    {
        Statement(sql);
        Results.Add((expect, count));
    }
}

/// <summary>How a dialect writes a batch's waits (<see cref="CommitDialect.Waits"/>).</summary>
internal enum WaitOrder { Grouped, Loop, InOrderWhenMixed }

/// <summary>A column of a row set: the name its values go by in the set (<c>v</c> + name) and the model column that types them.</summary>
internal readonly record struct SetColumn(string Name, IProperty Column)
{
    public string Ref(string alias) => $"{alias}.\"v{Name}\"";
}

/// <summary>
/// One engine's dialect of the owned commit: how a statement reports its affected rows, how a sent message reports its
/// seq, how a row set is read from its JSON parameter, and the SQL that differs. The shape of the commit is
/// <see cref="EfStore"/>'s (EfStore.Owned.cs).
/// </summary>
internal abstract class CommitDialect
{
    /// <summary>Database time in milliseconds, as an SQL expression.</summary>
    public abstract string Now { get; }
    public virtual string Quote(string sql) => sql;
    public abstract string True { get; }
    public abstract string False { get; }

    /// <summary>Statements that open every command.</summary>
    public virtual string Prelude => "";

    /// <summary>Whether an exception says the commit did not land (a server-side count check): answered as the fence, not as a failure.</summary>
    public virtual bool NotLanded(Exception e) => false;

    /// <summary>For a <see cref="NotLanded"/> exception, whether the fence had held (a later count failed); null when the exception does not say.</summary>
    public virtual bool? FenceHeldAfter(Exception e) => null;

    /// <summary>
    /// The fence, for k rows in ascending Id order: Position moves where
    /// (Id, Epoch, Position) is what the owner believes. The result says how many rows matched (must be k) and the time.
    /// <paramref name="ignoreCount"/> is the FenceIgnoresCount mutation: a dialect whose server checks the count skips that check too.
    /// </summary>
    public abstract void Fence(OwnedCommand c, IReadOnlyList<FenceRow> rows, bool unfenced, bool ignoreCount = false);

    /// <summary>A statement that must affect exactly <paramref name="count"/> rows, else the commit did not land.</summary>
    public abstract void Checked(OwnedCommand c, string dml, int count);

    /// <summary>A statement whose count does not matter (idempotent).</summary>
    public abstract void Free(OwnedCommand c, string dml);

    /// <summary>
    /// Row sets of up to this many rows are a parameterised VALUES list (<see cref="ValuesSelect"/>), padded with rows of
    /// NULLs to the next of 1, 2, 4, 8, ... rows, so its text is one of a few. Larger sets are one JSON parameter. A small
    /// VALUES list costs the database less than unpacking JSON, a large one more parameters than the JSON costs to read;
    /// the engine's default is measured (the commit-bench case of the EF conformance runner). 0: always JSON.
    /// </summary>
    public int ValuesRows { get; set; }

    /// <summary>
    /// The rows of <paramref name="rows"/> as a derived table <c>(...) AS alias</c>: column <c>ord</c> is a row's place
    /// (1-based), and each of <paramref name="columns"/> is <c>v</c> + its name, typed as its model column. Its text depends
    /// on the columns and on the size bucket of the rows (<see cref="ValuesRows"/>), never on their values.
    /// </summary>
    public string Set(OwnedCommand c, string alias, IReadOnlyList<SetColumn> columns, IReadOnlyList<object?[]> rows) =>
        rows.Count > 0 && rows.Count <= ValuesRows
            ? $"({ValuesSelect(ValuesList(c, columns, rows), columns)}) AS {alias}"
            : $"({SetSelect(c.P<InstanceEntity>("State", SetJson(columns, rows)), columns)}) AS {alias}";

    /// <summary>
    /// The rows as VALUES rows, each a parameter per value typed as its column, then rows of NULLs up to the next power of
    /// two; the SELECT around them (<see cref="ValuesSelect"/>) keeps the rows whose ord is not NULL.
    /// </summary>
    private List<string> ValuesList(OwnedCommand c, IReadOnlyList<SetColumn> columns, IReadOnlyList<object?[]> rows)
    {
        var size = 1;
        while (size < rows.Count) size <<= 1;
        var list = new List<string>(size);
        for (var r = 0; r < size; r++)
            list.Add(r < rows.Count
                ? (r + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + string.Concat(columns.Select((column, i) => ", " + c.P(column.Column, rows[r][i])))
                : "NULL" + string.Concat(Enumerable.Repeat(", NULL", columns.Count)));
        return list;
    }

    /// <summary>The SELECT over VALUES rows (each "ord, v0, v1, ..."): PostgreSQL and SQL Server name the columns on the VALUES.</summary>
    protected virtual string ValuesSelect(IReadOnlyList<string> rows, IReadOnlyList<SetColumn> columns) =>
        $"SELECT * FROM (VALUES {string.Join(", ", rows.Select(row => "(" + row + ")"))}) AS v(\"ord\"{string.Concat(columns.Select(column => $", \"v{column.Name}\""))}) WHERE v.\"ord\" IS NOT NULL";

    /// <summary>The SELECT that reads a row set's JSON array of rows (each <c>[ord, v0, v1, ...]</c>).</summary>
    protected abstract string SetSelect(string json, IReadOnlyList<SetColumn> columns);

    /// <summary>
    /// Whether a column's values are text. A row set reads them as the engine's unbounded text type: a value longer than
    /// its column is then refused by the column, as a typed parameter was, where a bounded type in the set would cut it.
    /// </summary>
    protected static bool Text(SetColumn column) =>
        (column.Column.GetRelationalTypeMapping().Converter?.ProviderClrType ?? column.Column.ClrType) == typeof(string);

    /// <summary>Whether a column's values are bytes, sent as hexadecimal text.</summary>
    protected static bool Bytes(SetColumn column) => column.Column.GetRelationalTypeMapping().Converter?.ProviderClrType == typeof(byte[])
        || column.Column.ClrType == typeof(byte[]);

    protected static string SetJson(IReadOnlyList<SetColumn> columns, IReadOnlyList<object?[]> rows)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        // Relaxed escaping: text outside ASCII is written as itself, so the parameter is not several times the values' size.
        using (var json = new System.Text.Json.Utf8JsonWriter(buffer, new System.Text.Json.JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartArray();
            for (var r = 0; r < rows.Count; r++)
            {
                json.WriteStartArray();
                json.WriteNumberValue(r + 1);
                for (var i = 0; i < columns.Count; i++)
                {
                    var value = rows[r][i];
                    if (value is not null && columns[i].Column.GetRelationalTypeMapping().Converter is { } converter) value = converter.ConvertToProvider(value);
                    switch (value)
                    {
                        case null: json.WriteNullValue(); break;
                        case string text: json.WriteStringValue(text); break;
                        case bool flag: json.WriteNumberValue(flag ? 1 : 0); break;
                        case byte[] bytes: json.WriteStringValue(Convert.ToHexString(bytes)); break;
                        case Enum or long or int or short or byte or sbyte or ushort or uint:
                            json.WriteNumberValue(Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)); break;
                        default: throw new NotSupportedException($"A row set cannot carry a {value.GetType().Name} ({columns[i].Name}).");
                    }
                }
                json.WriteEndArray();
            }
            json.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>An UPDATE of table <paramref name="table"/> (alias <c>t</c>) joined with a row set: <paramref name="set"/> assigns columns of t.</summary>
    public abstract string UpdateJoin(string table, IReadOnlyList<(string Column, string Value)> set, string source, string on);

    /// <summary>A DELETE of the rows of <paramref name="table"/> (alias <c>t</c>) that a row set's row matches.</summary>
    public abstract string DeleteJoin(string table, string source, string on);

    /// <summary>The value that <paramref name="select"/>, a query without its first word, finds in its last row by <paramref name="order"/>.</summary>
    public virtual string Last(string select, string order) => $"(SELECT {select} ORDER BY {order} DESC LIMIT 1)";

    /// <summary>An INSERT of what <paramref name="select"/> reads from <paramref name="queries"/>, which can refer to themselves.</summary>
    public virtual string InsertRecursive(string insert, string queries, string select) => $"{insert}\nWITH RECURSIVE {queries}\n{select}";

    /// <summary>
    /// A DELETE of up to <paramref name="count"/> rows of <paramref name="table"/> whose <paramref name="until"/> has passed,
    /// oldest first. Several nodes may run it at once.
    /// </summary>
    public abstract string DeleteExpired(string table, string until, int count, string and = "");

    // The clock is read once, in a subquery: PostgreSQL seeks an index only by a value that is fixed for the statement.
    protected string Expired(string until, string and) => $"""WHERE "{until}" < (SELECT {Now}){and}""";

    /// <summary>
    /// An insert of messages: <paramref name="rows"/> is a VALUES list or a SELECT from a row set, in send order either way;
    /// the result yields their seqs, ascending in send order. <paramref name="key"/> matches a message row <c>t</c> with a
    /// row of <paramref name="keys"/>, a set of the messages' keys only (MySQL reads the seqs back by key).
    /// </summary>
    public abstract void InsertMessages(OwnedCommand c, string columns, string rows, Func<string> keys, string key, int count);

    /// <summary>The seq of a sent message, as an expression of its place in send order, where the store assigns it (SQLite); null where the database does.</summary>
    public virtual string? Seq(string ordinal) => null;

    /// <summary>After aliased inserts (SQL Server, MySQL): each row the database holds under an alias (set columns Row, Actor) must be equal to both spellings.</summary>
    public virtual void AliasCheck(OwnedCommand c, string source, int count) => throw new NotSupportedException("This engine has no actor aliases.");

    /// <summary>Waits that may be there already (set columns Key, Instance, Wait, Partition): each is inserted once.</summary>
    public abstract string SubscribeIfAbsent(string source);

    /// <summary>Whether a small set of rows is written as plain statements (RowGroups.Plain); SQL Server keeps its row sets, which it compiles once.</summary>
    public virtual bool PlainSmallSets => true;

    /// <summary>Waits as VALUES rows "(key, instance, wait, partition), ...", each inserted once.</summary>
    public virtual string SubscribeRows(string rows) => throw new NotSupportedException("This engine writes its waits as row sets.");

    /// <summary>
    /// A list of row values for a row-value IN: <c>(VALUES (..), (..))</c>, a subquery, which SQLite requires on the right of
    /// a row-value IN; MySQL writes <c>((..), (..))</c>.
    /// </summary>
    public virtual string TupleList(IEnumerable<string> tuples) => "(VALUES " + string.Join(", ", tuples) + ")";

    /// <summary>
    /// How a batch's waits are written. Two waits of a batch can name one Subscriptions row in spellings that differ where
    /// the engine compares keys under a case- or accent-insensitive collation (SQL Server, MySQL); their subscribe and
    /// unsubscribe must then apply in the batch's order, as one statement each did. Grouped: one subscribe set and one
    /// unsubscribe set (keys compare exactly). Loop: every batch, all waits in one server-side loop in batch order.
    /// InOrderWhenMixed: a batch that subscribes and unsubscribes writes one statement per wait in batch order.
    /// </summary>
    public virtual WaitOrder Waits => WaitOrder.Grouped;

    /// <summary>For <see cref="WaitOrder.Loop"/>: the waits (set columns There, Key, Instance, Wait, Partition) in batch order, each applied by a statement of its own.</summary>
    public virtual void WaitLoop(OwnedCommand c, IReadOnlyList<SetColumn> columns, IReadOnlyList<object?[]> rows) =>
        throw new NotSupportedException("This engine groups its waits.");

    /// <summary>Reads one result set as the dialect wrote it: the row count it stands for, and the values it carries (the fence's time, or seqs).</summary>
    public abstract Task<(long Count, List<long> Values)> ReadAsync(System.Data.Common.DbDataReader reader, Expect kind, int count, CancellationToken cancellationToken);

    /// <summary>Locks the fence rows with these ids before the fence's UPDATE; the statement counts them (a missing row: the fence missed).</summary>
    protected abstract void Lock(OwnedCommand c, IReadOnlyList<int> ids);

    /// <summary>
    /// The k fence rows, locked before the fence's UPDATE so that two owners over overlapping rows cannot wait for each other:
    /// in ascending Id, one statement. Rows in another order come only from the UnorderedFenceLocks
    /// mutation, and are locked one statement per row in that order.
    /// </summary>
    protected void LockRows(OwnedCommand c, IReadOnlyList<FenceRow> rows)
    {
        if (rows.Zip(rows.Skip(1)).All(p => p.First.Id < p.Second.Id)) Lock(c, [.. rows.Select(r => r.Id)]);
        else foreach (var r in rows) Lock(c, [r.Id]);
    }

    protected static string Id(OwnedCommand c, int id) => c.P<PartitionEntity>("Id", id);
    protected static string Epoch(OwnedCommand c, long epoch) => c.P<PartitionEntity>("Epoch", epoch);
    protected static string Position(OwnedCommand c, long position) => c.P<PartitionEntity>("Position", position);
    /// <summary>Also writes the due-backlog estimate of one fence row, if it has one.</summary>
    /// <remarks>It has the type of a partition id, so that the column need not be in the model.</remarks>
    protected static string Backlog(OwnedCommand c, FenceRow row) =>
        row.Backlog is { } backlog ? $", \"Backlog\" = {c.P<PartitionEntity>("Id", backlog)}" : "";

    /// <summary>The same for the rows of <see cref="FenceSet"/> as f, joined with the partitions as <paramref name="partitions"/>.</summary>
    protected static string Backlogs(IReadOnlyList<FenceRow> rows, string partitions) =>
        HasBacklog(rows) ? $", \"Backlog\" = COALESCE(f.\"vBacklog\", {partitions}.\"Backlog\")" : "";

    private static bool HasBacklog(IReadOnlyList<FenceRow> rows) => rows.Any(row => row.Backlog.HasValue);

    /// <summary>A row count the server compares with, as a parameter (an int).</summary>
    protected static string Count(OwnedCommand c, int count) => c.P<PartitionEntity>("Id", count);

    /// <summary>The ids of fence rows, as a row set with column vId.</summary>
    protected string IdSet(OwnedCommand c, string alias, IEnumerable<int> ids) =>
        Set(c, alias, [new("Id", c.Column<PartitionEntity>("Id"))], [.. ids.Select(id => new object?[] { id })]);

    /// <summary>Fence rows as a row set: vId, vEpoch, vPos, vNp and, when a row has one, vBacklog.</summary>
    protected string FenceSet(OwnedCommand c, string alias, IReadOnlyList<FenceRow> rows)
    {
        var includeBacklog = HasBacklog(rows);
        var (id, epoch, position) = (c.Column<PartitionEntity>("Id"), c.Column<PartitionEntity>("Epoch"), c.Column<PartitionEntity>("Position"));
        SetColumn[] columns = includeBacklog
            ? [new("Id", id), new("Epoch", epoch), new("Pos", position), new("Np", position), new("Backlog", id)]
            : [new("Id", id), new("Epoch", epoch), new("Pos", position), new("Np", position)];
        return Set(c, alias, columns, [.. rows.Select(r => includeBacklog
            ? new object?[] { r.Id, r.Epoch, r.Position, r.NewPosition, r.Backlog }
            : new object?[] { r.Id, r.Epoch, r.Position, r.NewPosition })]);
    }

    /// <summary>The fenced partitions, as a SELECT a statement tests "Partition" against.</summary>
    /// <remarks>Up to <see cref="ValuesRows"/> partitions on an engine that writes small sets plainly, a list of parameters, which plans as the partition's index range.</remarks>
    public string PartitionSet(OwnedCommand c, IReadOnlyList<int> partitions) => PlainSmallSets && partitions.Count is > 0 && partitions.Count <= ValuesRows
        ? string.Join(", ", partitions.Select(p => c.P<MessageEntity>("Partition", p)))
        : $"SELECT b.\"vPartition\" FROM {Set(c, "b", [new("Partition", c.Column<MessageEntity>("Partition"))], [.. partitions.Select(p => new object?[] { p })])}";

    /// <summary>The epoch of a message row's partition (message row alias <c>t</c>), for a mark: one value for one partition, else one per partition.</summary>
    public string EpochOfPartition(OwnedCommand c, IReadOnlyList<KeyValuePair<int, long>> epochs) => epochs.Count == 1
        ? c.P<MessageEntity>("Seen", epochs[0].Value)
        : $"(SELECT e.\"vSeen\" FROM {Set(c, "e", [new("Partition", c.Column<MessageEntity>("Partition")), new("Seen", c.Column<MessageEntity>("Seen"))], [.. epochs.Select(e => new object?[] { e.Key, e.Value })])} WHERE e.\"vPartition\" = t.\"Partition\")";

    protected static string Assignments(IReadOnlyList<(string Column, string Value)> set, string qualifier = "") =>
        string.Join(", ", set.Select(a => $"{qualifier}\"{a.Column}\" = {a.Value}"));
}

/// <summary>
/// PostgreSQL and SQLite: every statement ends in RETURNING, so every statement yields one result set and the rows it
/// returns are the rows it affected. A fence row returns the time; a sent message returns its seq.
/// </summary>
internal abstract class ReturningDialect(string now, string @true, string @false) : CommitDialect
{
    public override string Now => now;
    public override string True => @true;
    public override string False => @false;

    public override void Fence(OwnedCommand c, IReadOnlyList<FenceRow> rows, bool unfenced, bool ignoreCount = false)
    {
        if (rows.Count == 1)
        {
            var r = rows[0];
            var set = Position(c, r.NewPosition) + Backlog(c, r);
            var held = unfenced ? "1 = 1" : $"\"Epoch\" = {Epoch(c, r.Epoch)} AND \"Position\" = {Position(c, r.Position)}";
            c.Statement($"""UPDATE "elsa_engine_partition" SET "Position" = {set} WHERE "Id" = {Id(c, r.Id)} AND ({held}) RETURNING {Now} AS "Value" """, Expect.Fence, 1);
            return;
        }
        // k rows: locked in ascending Id order first, then one UPDATE.
        LockRows(c, rows);
        var matched = unfenced ? "1 = 1" : """ "elsa_engine_partition"."Epoch" = f."vEpoch" AND "elsa_engine_partition"."Position" = f."vPos" """;
        c.Statement($"""UPDATE "elsa_engine_partition" SET "Position" = f."vNp"{Backlogs(rows, "\"elsa_engine_partition\"")} FROM {FenceSet(c, "f", rows)} WHERE "elsa_engine_partition"."Id" = f."vId" AND ({matched}) RETURNING {Now} AS "Value" """, Expect.Fence, rows.Count);
    }

    public override void Checked(OwnedCommand c, string dml, int count) => c.Statement(dml + " RETURNING 1", Expect.Count, count);
    public override void Free(OwnedCommand c, string dml) => c.Statement(dml + " RETURNING 1", Expect.Skip);

    public override string UpdateJoin(string table, IReadOnlyList<(string Column, string Value)> set, string source, string on) =>
        $"""UPDATE "{table}" AS t SET {Assignments(set)} FROM {source} WHERE {on}""";

    /// <summary>The rows in send order make the seqs: identity (PostgreSQL) or max + place (SQLite), assigned row by row.</summary>
    public override void InsertMessages(OwnedCommand c, string columns, string rows, Func<string> keys, string key, int count) =>
        c.Statement($"""INSERT INTO "elsa_engine_message" ({columns}) {rows} RETURNING "Seq" """, Expect.Seq, count);

    /// <summary>PostgreSQL: the locking read sorts first, then locks (LockRows above Sort). SQLite has one writer and no lock statement.</summary>
    protected override void Lock(OwnedCommand c, IReadOnlyList<int> ids) =>
        c.Statement($"""SELECT "Id" FROM "elsa_engine_partition" WHERE "Id" IN (SELECT l."vId" FROM {IdSet(c, "l", ids)}) ORDER BY "Id" FOR UPDATE""", Expect.Count, ids.Count);

    public override string SubscribeRows(string rows) =>
        $"""INSERT INTO "elsa_engine_subscription" ("Key", "Actor", "Wait", "Partition") VALUES {rows} ON CONFLICT DO NOTHING""";

    /// <summary>A WHERE keeps SQLite from reading ON CONFLICT as a join's ON.</summary>
    public override string SubscribeIfAbsent(string source) =>
        $"""INSERT INTO "elsa_engine_subscription" ("Key", "Actor", "Wait", "Partition") SELECT s."vKey", s."vActor", s."vWait", s."vPartition" FROM {source} WHERE 1 = 1 ON CONFLICT DO NOTHING""";

    public override async Task<(long Count, List<long> Values)> ReadAsync(System.Data.Common.DbDataReader reader, Expect kind, int count, CancellationToken cancellationToken)
    {
        var (rows, values) = (0L, new List<long>());
        while (await reader.ReadAsync(cancellationToken))
            if (rows++ == 0 && kind is Expect.Fence || kind is Expect.Seq) values.Add(reader.GetInt64(0));
        if (kind is Expect.Seq) values.Sort();     // seqs are assigned in send order; RETURNING need not keep it
        return (rows, values);
    }
}

/// <summary>PostgreSQL (Npgsql): one command of many statements is one round trip; identity assigns seq.</summary>
internal sealed class PgCommitDialect() : ReturningDialect(EfStore.RootClockMilliseconds, "true", "false")
{
    /// <summary>
    /// The engine's dialect of the owned commit; every engine has one. Its small-set
    /// threshold (<see cref="CommitDialect.ValuesRows"/>) is measured with the EF conformance runner's commit-bench, database
    /// CPU per commit for Durable and Balanced workflows at batches 1 to 16 (#6350): plain statements cost less up to 4 rows on
    /// PostgreSQL (without automatic preparation; equal with it), up to 8 on MySQL, and for single rows on SQLite (client CPU);
    /// SQL Server compiles each text once and keeps its row sets.
    /// </summary>
    public static CommitDialect For(Engine? engine, bool postgres) => engine switch
    {
        null when postgres => new PgCommitDialect { ValuesRows = 4 },
        null => new SqliteCommitDialect { ValuesRows = 1 },
        SqlServerEngine => new SqlServerCommitDialect { ValuesRows = 0 },
        MySqlEngine => new MySqlCommitDialect { ValuesRows = 8 },
        _ => throw new NotSupportedException($"No owned commit dialect for {engine.GetType().Name}."),
    };

    /// <summary>jsonb_array_elements: each element a row, its values cast to the model column's type; bytes from hexadecimal.</summary>
    protected override string SetSelect(string json, IReadOnlyList<SetColumn> columns) =>
        "SELECT (j->>0)::integer AS \"ord\"" + string.Concat(columns.Select((column, i) =>
            $", {(Bytes(column) ? $"decode(j->>{i + 1}, 'hex')" : $"(j->>{i + 1})::{Type(column)}")} AS \"v{column.Name}\""))
        + $" FROM jsonb_array_elements(CAST({json} AS jsonb)) AS j";

    private static string Type(SetColumn column) => column.Column.GetColumnType() is var type && Text(column) && type != "jsonb" ? "text" : type;

    public override string DeleteJoin(string table, string source, string on) => $"""DELETE FROM "{table}" AS t USING {source} WHERE {on}""";

    /// <summary>Rows that another transaction holds are left for the next call, so no node waits for another.</summary>
    public override string DeleteExpired(string table, string until, int count, string and = "") => $"""
        DELETE FROM "{table}" WHERE ctid = ANY(ARRAY(
            SELECT ctid FROM "{table}" {Expired(until, and)} ORDER BY "{until}" LIMIT {count} FOR UPDATE SKIP LOCKED))
        """;
}

/// <summary>
/// SQL Server (SqlClient): one T-SQL batch per round trip. The server checks every count itself (IF @@ROWCOUNT &lt;&gt; n
/// THROW), so a stale owner's batch stops at the fence before it touches a message row (the partition row is the
/// first lock, as in the take), and the client reads only the fence's time and the seqs. Error 51010 is
/// the fence, 51011 a count, 51029 an actor alias that names another row; each is answered as "not landed". SQL Server
/// compiles and caches a plan per batch text, so the counts it compares with are parameters too.
/// </summary>
internal sealed class SqlServerCommitDialect : CommitDialect
{
    public const int FenceMissed = 51010, CountMismatch = 51011, AliasMismatch = 51029;

    public override string Now => "DATEDIFF_BIG(millisecond, '1970-01-01', SYSUTCDATETIME())";
    public override string True => "1";
    public override string False => "0";
    /// <summary>XACT_ABORT: any error, THROW included, ends the batch and rolls the transaction back; the client never sends COMMIT after one.</summary>
    public override string Prelude => "SET NOCOUNT ON; SET XACT_ABORT ON; DECLARE @engine_locked int;\n";

    public override string Last(string select, string order) => $"(SELECT TOP (1) {select} ORDER BY {order} DESC)";

    // The queries limit their own depth, and the limit of SQL Server is lower.
    public override string InsertRecursive(string insert, string queries, string select) =>
        $"WITH {queries}\n{insert}\n{select}\nOPTION (MAXRECURSION 0)";

    /// <summary>OPENJSON with an explicit schema: each column typed as the model column; bytes from hexadecimal (style 2).</summary>
    protected override string SetSelect(string json, IReadOnlyList<SetColumn> columns) =>
        "SELECT j.\"ord\"" + string.Concat(columns.Select(column => Bytes(column)
            ? $", CONVERT({column.Column.GetColumnType()}, j.\"v{column.Name}\", 2) AS \"v{column.Name}\""
            : $", j.\"v{column.Name}\""))
        + $" FROM OPENJSON({json}) WITH ({Schema(columns)}) AS j";

    /// <summary>The WITH schema of a row: ord, then each column; OPENJSON's text compares under the stored column's collation.</summary>
    private static string Schema(IReadOnlyList<SetColumn> columns) => "\"ord\" int '$[0]'" + string.Concat(columns.Select((column, i) =>
        $", \"v{column.Name}\" {(Bytes(column) || Text(column) ? "nvarchar(max)" : column.Column.GetColumnType())} '$[{i + 1}]'"));

    /// <summary>
    /// Waits in batch order, one at a time: the rows go to a table variable keyed by their place (each as a one-row array,
    /// which OPENJSON reads with the set's schema), and a loop subscribes or
    /// unsubscribes each with a statement of its own, so each sees the ones before it, whatever spellings the collation
    /// takes as one key. The text is the same for every batch.
    /// </summary>
    public override WaitOrder Waits => WaitOrder.Loop;

    public override bool PlainSmallSets => false;

    public override void WaitLoop(OwnedCommand c, IReadOnlyList<SetColumn> columns, IReadOnlyList<object?[]> rows)
    {
        var row = $"OPENJSON(w.\"row\") WITH ({Schema(columns)}) AS s";
        c.Statement($"""
            DECLARE @engine_waits TABLE ("ord" int PRIMARY KEY, "row" nvarchar(max));
            INSERT INTO @engine_waits ("ord", "row") SELECT CAST(r.[key] AS int), CONCAT(N'[', r.value, N']') FROM OPENJSON({c.P<InstanceEntity>("State", SetJson(columns, rows))}) AS r;
            DECLARE @engine_wait int = (SELECT MIN("ord") FROM @engine_waits);
            WHILE @engine_wait IS NOT NULL
            BEGIN
                INSERT INTO "elsa_engine_subscription" ("Key", "Actor", "Wait", "Partition") SELECT s."vKey", s."vActor", s."vWait", s."vPartition" FROM @engine_waits AS w CROSS APPLY {row} WHERE w."ord" = @engine_wait AND s."vThere" = 1 AND NOT EXISTS (SELECT 1 FROM "elsa_engine_subscription" AS x WHERE x."Key" = s."vKey" AND x."Actor" = s."vActor" AND x."Wait" = s."vWait");
                DELETE t FROM @engine_waits AS w CROSS APPLY {row} INNER JOIN "elsa_engine_subscription" AS t ON t."Key" = s."vKey" AND t."Actor" = s."vActor" AND t."Wait" = s."vWait" AND t."Partition" = s."vPartition" WHERE w."ord" = @engine_wait AND s."vThere" = 0;
                SET @engine_wait = (SELECT MIN("ord") FROM @engine_waits WHERE "ord" > @engine_wait);
            END
            """);
    }

    public override bool NotLanded(Exception e)
    {
        for (var inner = e; inner is not null; inner = inner.InnerException)
            if (inner is Microsoft.Data.SqlClient.SqlException { Number: FenceMissed or CountMismatch or AliasMismatch }) return true;
        return false;
    }

    public override bool? FenceHeldAfter(Exception e)
    {
        for (var inner = e; inner is not null; inner = inner.InnerException)
            if (inner is Microsoft.Data.SqlClient.SqlException { Number: FenceMissed or CountMismatch or AliasMismatch } sql) return sql.Number != FenceMissed;
        return null;
    }

    private static string Throw(int number, string what) => $"THROW {number}, '{what}', 1";

    /// <summary>
    /// An update lock on each row, in ascending Id, one seek at a time: the ids go to a table variable keyed by Id, and a
    /// server-side loop takes the next larger id and locks its row. The order is the loop's, whatever plan the optimizer
    /// picks for a join (an optimized nested loops join may reorder its outer rows). One id (the UnorderedFenceLocks
    /// mutation locks row by row in the batch's order) is one seek.
    /// </summary>
    protected override void Lock(OwnedCommand c, IReadOnlyList<int> ids)
    {
        if (ids.Count == 1)
        {
            c.Statement($"""SELECT @engine_locked = COUNT(*) FROM "elsa_engine_partition" WITH (UPDLOCK, ROWLOCK) WHERE "Id" = {Id(c, ids[0])}; IF @engine_locked <> 1 {Throw(FenceMissed, "engine fence: a partition row is missing")}""");
            return;
        }
        c.Statement($"""
            DECLARE @engine_ids TABLE ("Id" int PRIMARY KEY);
            INSERT INTO @engine_ids ("Id") SELECT l."vId" FROM {IdSet(c, "l", ids)};
            DECLARE @engine_id int = (SELECT MIN("Id") FROM @engine_ids);
            SET @engine_locked = 0;
            WHILE @engine_id IS NOT NULL
            BEGIN
                SELECT @engine_locked = @engine_locked + COUNT(*) FROM "elsa_engine_partition" WITH (UPDLOCK, ROWLOCK) WHERE "Id" = @engine_id;
                SET @engine_id = (SELECT MIN("Id") FROM @engine_ids WHERE "Id" > @engine_id);
            END;
            IF @engine_locked <> {Count(c, ids.Count)} {Throw(FenceMissed, "engine fence: a partition row is missing")}
            """);
    }

    public override void Fence(OwnedCommand c, IReadOnlyList<FenceRow> rows, bool unfenced, bool ignoreCount = false)
    {
        string matched;
        if (rows.Count == 1)
        {
            var r = rows[0];
            var held = unfenced ? "1 = 1" : $"\"Epoch\" = {Epoch(c, r.Epoch)} AND \"Position\" = {Position(c, r.Position)}";
            matched = $"""UPDATE "elsa_engine_partition" SET "Position" = {Position(c, r.NewPosition)}{Backlog(c, r)} WHERE "Id" = {Id(c, r.Id)} AND ({held})""";
        }
        else
        {
            // k rows: an update lock on each in ascending Id order first, then one UPDATE.
            LockRows(c, rows);
            matched = $"""UPDATE p SET "Position" = f."vNp"{Backlogs(rows, "p")} FROM {FenceSet(c, "f", rows)} INNER LOOP JOIN "elsa_engine_partition" AS p ON p."Id" = f."vId" WHERE {(unfenced ? "1 = 1" : "p.\"Epoch\" = f.\"vEpoch\" AND p.\"Position\" = f.\"vPos\"")}""";
        }
        // The fence's count is checked twice: by the server, which stops the batch, and by the client, which reads it back. The
        // FenceIgnoresCount mutation skips both, else the server's check alone would mask it.
        c.Statement(matched);
        c.Statement($"DECLARE @engine_fenced int = @@ROWCOUNT;" + (ignoreCount ? "" : $" IF @engine_fenced <> {Count(c, rows.Count)} {Throw(FenceMissed, "engine fence: the partition is no longer held by this owner at this position")}"));
        c.Statement($"""SELECT @engine_fenced AS "Matched", {Now} AS "Now" """, Expect.Fence, rows.Count);
    }

    public override void Checked(OwnedCommand c, string dml, int count) => c.Statement($"{dml}; IF @@ROWCOUNT <> {Count(c, count)} {Throw(CountMismatch, "engine commit: a row count did not match")}");
    public override void Free(OwnedCommand c, string dml) => c.Statement(dml);

    public override string UpdateJoin(string table, IReadOnlyList<(string Column, string Value)> set, string source, string on) =>
        $"""UPDATE t SET {Assignments(set)} FROM {source} INNER JOIN "{table}" AS t ON {on}""";

    public override string DeleteJoin(string table, string source, string on) => $"""DELETE t FROM {source} INNER JOIN "{table}" AS t ON {on}""";

    public override string DeleteExpired(string table, string until, int count, string and = "") =>
        $"""DELETE TOP ({count}) FROM "{table}" WITH (READPAST) {Expired(until, and)}""";

    /// <summary>
    /// INSERT ... SELECT ... ORDER BY (or a VALUES list) assigns identity values in send order; OUTPUT yields them, sorted
    /// ascending they are in send order. Messages has no trigger, so OUTPUT needs no INTO.
    /// </summary>
    public override void InsertMessages(OwnedCommand c, string columns, string rows, Func<string> keys, string key, int count)
    {
        c.Statement($"""INSERT INTO "elsa_engine_message" ({columns}) OUTPUT inserted."Seq" {rows}""", Expect.Seq, count);
        c.Statement($"IF @@ROWCOUNT <> {Count(c, count)} {Throw(CountMismatch, "engine commit: a message insert did not match")}");
    }

    public override void AliasCheck(OwnedCommand c, string source, int count) =>
        c.Statement($"""IF (SELECT COUNT(*) FROM {source} INNER JOIN "elsa_engine_actor" AS t ON t."Id" = s."vRow" AND t."Id" = s."vActor") <> {Count(c, count)} {Throw(AliasMismatch, "engine actor alias mismatch")}""");

    public override string SubscribeIfAbsent(string source) =>
        $"""INSERT INTO "elsa_engine_subscription" ("Key", "Actor", "Wait", "Partition") SELECT s."vKey", s."vActor", s."vWait", s."vPartition" FROM {source} WHERE NOT EXISTS (SELECT 1 FROM "elsa_engine_subscription" AS x WHERE x."Key" = s."vKey" AND x."Actor" = s."vActor" AND x."Wait" = s."vWait")""";

    public override async Task<(long Count, List<long> Values)> ReadAsync(System.Data.Common.DbDataReader reader, Expect kind, int count, CancellationToken cancellationToken)
    {
        var values = new List<long>();
        if (kind == Expect.Fence)
        {
            if (!await reader.ReadAsync(cancellationToken)) return (0, values);
            values.Add(reader.GetInt64(1));
            return (reader.GetInt32(0), values);
        }
        while (await reader.ReadAsync(cancellationToken)) values.Add(reader.GetInt64(0));
        values.Sort();
        return (values.Count, values);
    }
}
