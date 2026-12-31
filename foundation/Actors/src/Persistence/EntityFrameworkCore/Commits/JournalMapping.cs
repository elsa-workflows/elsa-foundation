using Elsa.Actors.Core;
using Elsa.Actors.Durable;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>SQL expressions available to the provider's registration of a journal projection.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public interface IJournalSql
{
    string Last(string select, string order);
    string InsertRecursive(string insert, string queries, string select);

    /// <summary>Joins the rows of <paramref name="table"/> that <paramref name="key"/> names for each row before it, found by an index.</summary>
    string JoinByKey(string table, string alias, string key);
}

/// <summary>How an EF provider projects one registered row type at its assigned journal position.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class JournalMapping
{
    private readonly string _alias;
    private readonly Func<object, int> _slot;
    private readonly (string Name, bool IsPayload, Func<object, string?> Read)[] _columns;
    private readonly Func<IJournalSql, string, string>[] _statements;

    private JournalMapping(Type type, string alias, Func<object, int> slot,
        (string Name, bool IsPayload, Func<object, string?> Read)[] columns, Func<IJournalSql, string, string>[] statements) =>
        (RowType, _alias, _slot, _columns, _statements) = (type, alias, slot, columns, statements);

    internal Type RowType { get; }

    /// <summary>Register the provider's fixed statement shapes separately from the actor's data.</summary>
    public static JournalMapping For<TRow>(string alias, Func<TRow, int> slot,
        (string Name, bool IsPayload, Func<TRow, string?> Read)[] columns, params Func<IJournalSql, string, string>[] statements) where TRow : notnull
    {
        ArgumentNullException.ThrowIfNull(slot);
        static bool Identifier(string s) => !string.IsNullOrEmpty(s) && s.All(char.IsAsciiLetter);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Partition", "Position", "Slot" };
        if (!Identifier(alias) || columns.Any(c => !Identifier(c.Name) || !names.Add(c.Name) || c.Read is null)
            || statements.Length == 0 || statements.Any(s => s is null))
            throw new ArgumentException("Expected a table alias, distinct columns and at least one statement.");
        return new(typeof(TRow), alias, row => slot((TRow)row),
            [.. columns.Select(c => (c.Name, c.IsPayload, (Func<object, string?>)(row => c.Read((TRow)row))))], [.. statements]);
    }

    internal object?[] Bind(JournalAppend append, object row)
    {
        var slot = _slot(row);
        if (slot < 0 || slot >= append.Row.EntryCount)
            throw new InvalidOperationException("The projected row must identify an entry in this journal append.");
        var values = new object?[3 + _columns.Length];
        values[0] = append.Partition;
        values[1] = append.Position;
        values[2] = slot;
        for (var i = 0; i < _columns.Length; i++) values[3 + i] = _columns[i].Read(row);
        return values;
    }

    internal void Write(OwnedCommand command, CommitDialect dialect, IReadOnlyList<object?[]> rows)
    {
        if (rows.Count == 0) return;
        SetColumn Column(string column, string? name = null) => new(name ?? column, command.Column<JournalEntity>(column));
        SetColumn[] columns = [Column("Partition"), Column("Position"), Column("Partition", "Slot"),
            .. _columns.Select(c => Column(c.IsPayload ? "Entries" : "Actor", c.Name))];
        var source = dialect.Set(command, _alias, columns, rows);
        foreach (var statement in _statements) dialect.Free(command, statement(dialect, source));
    }
}

/// <summary>The selected provider's synchronous binding of an ordered journal projector to its two row mappings.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class JournalProjection
{
    private readonly IActorJournalProjector _projector;
    private readonly JournalMapping _first;
    private readonly JournalMapping _second;

    public JournalProjection(IActorJournalProjector projector, JournalMapping first, JournalMapping second)
    {
        ArgumentNullException.ThrowIfNull(projector);
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        if (first.RowType == second.RowType) throw new ArgumentException("Each projected type requires a distinct mapping.");
        (_projector, _first, _second) = (projector, first, second);
    }

    internal void Write(OwnedCommand command, CommitDialect dialect, IEnumerable<JournalAppend> journal)
    {
        var (first, second) = Stage(journal);
        _first.Write(command, dialect, first);
        _second.Write(command, dialect, second);
    }

    /// <summary>Stages facts at the provider's journal positions before adding any projection statements.</summary>
    internal (IReadOnlyList<object?[]> First, IReadOnlyList<object?[]> Second) Stage(IEnumerable<JournalAppend> journal)
    {
        List<object?[]> first = [], second = [];
        foreach (var append in journal)
        {
            var stager = new ActorRowStager(_first.RowType, row =>
            {
                if (row.GetType() == _first.RowType) first.Add(_first.Bind(append, row));
                else second.Add(_second.Bind(append, row));
            }, _second.RowType);
            try { _projector.Project(append.Row, stager); }
            finally { stager.Close(); }
        }
        return (first, second);
    }
}
