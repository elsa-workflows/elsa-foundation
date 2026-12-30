using Elsa.Actors.Core;
using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore;

internal readonly record struct ActorListKeys(byte[]? First, byte[]? Second);
internal sealed class ActorListReader(ActorSnapshot snapshot, string tenant, Func<KeyValuePair<string,string>,ActorListKeys>? keys = null)
{
    private readonly ListDialect dialect = ListDialect.For(snapshot.Engine);
    internal sealed record RootHeader(string Model, string Definition, string TypeData, KeyValuePair<string, string>[] Labels, bool EscapedState);
    internal const string ParkTerminating = "terminating";
    internal const string ParkDeleting = "deleting";
    private IQueryable<ActorListItemEntity> Listed => snapshot.Engine.Set<ActorListItemEntity>().Where(run => run.Tenant == tenant);

    internal async Task<RootListItem?> ReadAsync(string reference, CancellationToken token) =>
        (await ToItemsAsync(Listed.Where(run => run.Reference == reference), token)).SingleOrDefault();

    internal async Task<RootListPage> ReadPageAsync(ActorQuery query, ActorListBookmark after, int limit, CancellationToken token) =>
        new(await ToItemsAsync(Sort(After(Filter(query, after), query.Order, after), query.Order).Take(limit), token), snapshot.Now);

    private IQueryable<ActorListItemEntity> Filter(ActorQuery query, ActorListBookmark after)
    {
        // A page that goes on from a bookmark starts there. With a second bound on the same side, SQLite could start from that one instead.
        var (from, to) = (query.From, query.To);
        if (after.Reference is not null && query.Order == ActorListOrder.OldestFirst) from = Math.Max(from ?? after.SortAt, after.SortAt);
        if (after.Reference is not null && query.Order == ActorListOrder.NewestFirst) to = Math.Min(to ?? after.SortAt, after.SortAt);

        var runs = Listed;
        if (from is not null) runs = runs.Where(run => run.SortAt >= from);
        if (to is not null) runs = runs.Where(run => run.SortAt <= to);
        if (query.Status is { } status) runs = runs.Where(run => run.Status == (int)status);
        if (query.Parked is { } parked) runs = runs.Where(run => run.ParkAt != null == parked);
        if (query.Type is { } name) runs = runs.Where(dialect.HasType(name));
        foreach (var label in query.Labels ?? new Dictionary<string, string>())
        {
            // The key only lets an index find the runs. The label itself is always compared too.
            if (keys != null)
            {
                var item = keys(label);
                if (item.First is { } first) runs = runs.Where(run => run.DefinitionKey == first);
                if (item.Second is { } second) runs = runs.Where(run => run.CorrelationKey == second);
            }
            runs = runs.Where(dialect.HasLabel(DurableKeyJson.Write(label)));
        }
        return runs;
    }

    private static IQueryable<ActorListItemEntity> After(IQueryable<ActorListItemEntity> runs, ActorListOrder order, ActorListBookmark after) =>
        after is not { Reference: { } reference, SortAt: var at } ? runs : order switch
        {
            ActorListOrder.OldestFirst => runs.Where(run => run.SortAt > at || string.Compare(run.Reference, reference) > 0),
            ActorListOrder.NewestFirst => runs.Where(run => run.SortAt < at || string.Compare(run.Reference, reference) < 0),
            _ => runs.Where(run => string.Compare(run.Reference, reference) > 0)
        };

    private static IQueryable<ActorListItemEntity> Sort(IQueryable<ActorListItemEntity> runs, ActorListOrder order) => order switch
    {
        ActorListOrder.OldestFirst => runs.OrderBy(run => run.SortAt).ThenBy(run => run.Reference),
        ActorListOrder.NewestFirst => runs.OrderByDescending(run => run.SortAt).ThenByDescending(run => run.Reference),
        _ => runs.OrderBy(run => run.Reference)
    };

    // The workflow is found through its birth, because only a primary key finds it without reading every deleted one that still has a row.
    private async Task<List<RootListItem>> ToItemsAsync(IQueryable<ActorListItemEntity> runs, CancellationToken token)
    {
        var births = snapshot.Engine.Set<RootBirthEntity>();
        var rows = await (
            from run in runs
            join birth in births on run.Reference equals birth.Reference
            join workflow in snapshot.Engine.Set<StoredActor>() on birth.Actor equals workflow.Id
            from parent in births.Where(parent => parent.Actor == workflow.Parent && parent.Tenant == tenant).DefaultIfEmpty()
            select new { Run = run, workflow.Header, ParentReference = parent.Reference }).AsNoTracking().ToListAsync(token);
        return rows.ConvertAll(row => ToItem(row.Run, row.Header!, row.ParentReference));
    }

    private static RootListItem ToItem(ActorListItemEntity run, string storedHeader, string? parent)
    {
        var status = (InstanceStatus)run.Status;
        // A parked workflow has failed, but it has not ended.
        if (status == InstanceStatus.Running || run.ParkAt is not null
            ? run.EndedAt is not null || run.TerminalRevision is not null
            : run.EndedAt is null || run.TerminalRevision is not > 0)
            throw new StoreFormatException("The actor list terminal mark is incomplete.");
        if (run.ParkAt is not null
            ? run.ParkAt <= 0 || status != InstanceStatus.Faulted || run.ParkFault is null || run.ParkRevision is not > 0
            : run.ParkFault is not null || run.ParkRevision is not null)
            throw new StoreFormatException("The actor list Park mark is incomplete.");
        if (run.ParkResolution is not (null or ParkTerminating or ParkDeleting) || run.ParkResolution is not null && run.ParkAt is null)
            throw new StoreFormatException("The actor list Park resolution is invalid.");

        var header = DurableKeyJson.Read<RootHeader>(storedHeader);
        return new(run.Reference, header.Model, status, run.EndedAt, run.TerminalRevision, header.TypeData,
            header.Labels.ToDictionary(StringComparer.Ordinal), run.ParkAt, run.ParkFault is null ? null : DurableKeyJson.Read<string>(run.ParkFault))
            { ParkRevision = run.ParkRevision, ParkResolution = run.ParkResolution, ParentReference = parent, SortAt = run.SortAt };
    }
}

internal class ListDialect
{
    internal static ListDialect For(DbContext db) => db.Database.ProviderName switch
    {
        "Npgsql.EntityFrameworkCore.PostgreSQL" => new PostgreSql(),
        "MySql.EntityFrameworkCore" => new MySql(),
        "Microsoft.EntityFrameworkCore.Sqlite" or "Microsoft.EntityFrameworkCore.SqlServer" => new ListDialect(),
        _ => throw new NotSupportedException(db.Database.ProviderName)
    };
    internal virtual string ToDocument(string json) => json;

    /// <summary>Whether a listed workflow has the type <paramref name="name"/>.</summary>
    internal virtual Expression<Func<ActorListItemEntity, bool>> HasType(string name)
    {
        var type = ToDocument(DurableKeyJson.Write(name));
        return run => run.Type == type;
    }

    /// <summary>
    /// Whether a listed workflow has a label. <paramref name="label"/> is the label as the list keeps it. No other text in the list contains it,
    /// because a quote within a label is escaped.
    /// </summary>
    internal virtual Expression<Func<ActorListItemEntity, bool>> HasLabel(string label) => run => run.Labels.Contains(label);
    private sealed class PostgreSql : ListDialect
    {
    internal override string ToDocument(string json) => EscapedCharacter.Replace(json, match => match.Value switch
    {
        """\u0000""" => """\\u0000""",
        """\\""" => """\\\\""",
        _ => match.Value
    });

    private static readonly Regex EscapedCharacter = new("""\\(?:u0000|.)""", RegexOptions.CultureInvariant);

    internal override Expression<Func<ActorListItemEntity, bool>> HasLabel(string label)
    {
        var labels = "[" + ToDocument(label) + "]";
        return run => EF.Functions.JsonContains(run.Labels, labels);
    }
    }
    private sealed class MySql : ListDialect
    {
    internal override Expression<Func<ActorListItemEntity, bool>> HasType(string name) => run => run.Type == name;

    // MySQL writes JSON in its own way, so the text of a label is not in the list.
    internal override Expression<Func<ActorListItemEntity, bool>> HasLabel(string label)
    {
        var labels = "[" + label + "]";
        return run => ActorMappings.JsonContains(run.Labels, labels);
    }
    }
}
