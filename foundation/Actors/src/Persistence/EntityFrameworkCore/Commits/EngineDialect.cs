using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Numerics;
using System.Runtime.CompilerServices;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using static Elsa.Actors.Persistence.EntityFrameworkCore.Commits.EfStore;
using ActorListItemEntity = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.ActorListItemEntity;
using JournalEntryEntity = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.JournalEntryEntity;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// What each database writes in its own way for the parts of the store that query the engine's EF model. Everything else is one query
/// for every database.
/// </summary>
internal abstract partial class EngineDialect
{
    internal static EngineDialect For(ActorDb db) =>
        db.Database.IsNpgsql() ? PostgreSqlDialect.Instance
        : db.Database.IsSqlite() ? SqliteDialect.Instance
        : db.Database.IsSqlServer() ? SqlServerDialect.Instance
        : db.Database.ProviderName == EfProviderNames.MySql ? MySqlDialect.Instance
        : throw new NotSupportedException("The engine's store has no dialect for this database.");

    /// <summary>The store writes its SQL with "double quotes" around names. This is <paramref name="sql"/> as the database reads it.</summary>
    internal virtual string Sql(string sql) => sql;

    /// <summary>Follows a table in a query that holds its rows of that table until the transaction ends, together with <see cref="ForUpdate"/>.</summary>
    internal virtual string HoldHint => "";

    /// <summary>Ends a query that holds its rows of <paramref name="tables"/>, in that order, until the transaction ends.</summary>
    internal abstract string ForUpdate(params string[] tables);

    /// <summary>The query for the rows of <paramref name="table"/> that <paramref name="where"/> finds, held until the transaction ends.</summary>
    protected abstract string SelectHeld(string table, string where, RowHold hold);

    /// <summary>The first <paramref name="count"/> of those rows by <paramref name="order"/> that no other transaction holds.</summary>
    protected abstract string SelectFree(string table, string where, string order, int count);

    /// <summary>Who else can hold the rows that a query holds.</summary>
    protected enum RowHold
    {
        /// <summary>Nobody.</summary>
        Alone,

        /// <summary>Every transaction that only needs them not to change.</summary>
        Shared
    }

    /// <summary>Whether a transaction failed only because of what others did at the same time, so that it can succeed when it runs again.</summary>
    internal virtual bool IsConflict(Exception error) => EfRelationalExceptionClassifier.IsUniqueConstraintViolation(error) ||
        EfRelationalExceptionClassifier.IsTransientWriteConflict(error);

    /// <summary>Gives the tenant {0} a horizon that no deleted event has reached, unless it has a horizon already.</summary>
    internal virtual string AddEventHorizon =>
        """INSERT INTO "elsa_engine_event_horizon" ("Tenant", "Through") VALUES ({0}, 0) ON CONFLICT ("Tenant") DO NOTHING""";

    /// <summary>A context on the engine's tables that takes part in the connection and the transaction of <paramref name="db"/>.</summary>
    internal DbContext Open(ActorDb db)
    {
        var context = db.OpenStoreContext();
        context.Database.SetDbConnection(db.Database.GetDbConnection());
        context.Database.SetCommandTimeout(db.Database.GetCommandTimeout());
        context.Database.AutoSavepointsEnabled = false;
        if (db.Database.CurrentTransaction is { } transaction)
            context.Database.UseTransaction(transaction.GetDbTransaction(), transaction.TransactionId);
        return context;
    }

    /// <summary>
    /// The rows of <typeparamref name="T"/> that <paramref name="where"/> finds. They don't change until the transaction ends, and
    /// others can hold them too.
    /// </summary>
    internal IQueryable<T> HoldShared<T>(DbContext context, string where, params object[] values) where T : class =>
        context.Set<T>().FromSqlRaw(Sql(SelectHeld(Table<T>(context), where, RowHold.Shared)), values);

    /// <summary>The rows of <typeparamref name="T"/> that <paramref name="where"/> finds. Nobody else holds or changes them until the transaction ends.</summary>
    internal IQueryable<T> Hold<T>(DbContext context, string where, params object[] values) where T : class =>
        context.Set<T>().FromSqlRaw(Sql(SelectHeld(Table<T>(context), where, RowHold.Alone)), values);

    /// <summary>The rows of the workflows <paramref name="ids"/>. Nobody else holds or changes them until the transaction ends.</summary>
    internal IQueryable<StoredActor> HoldWorkflows(DbContext context, string[] ids)
    {
        var (where, values) = WithIds(ids);
        return Hold<StoredActor>(context, where, values);
    }

    /// <summary>The rows of the workflows <paramref name="ids"/>. They don't change until the transaction ends, and others can hold them too.</summary>
    internal IQueryable<StoredActor> HoldWorkflowsShared(DbContext context, string[] ids)
    {
        var (where, values) = WithIds(ids);
        return HoldShared<StoredActor>(context, where, values);
    }

    // Repeating the last one gives a statement with one of a few lengths, which the database and EF can reuse.
    private static (string Where, object[] Values) WithIds(string[] ids)
    {
        var values = new object[BitOperations.RoundUpToPowerOf2((uint)ids.Length)];
        Array.Fill(values, ids[^1]);
        ids.CopyTo(values, 0);
        return ($"\"Id\" IN ({string.Join(", ", values.Select((_, index) => $"{{{index}}}"))})", values);
    }

    /// <summary>
    /// The first <paramref name="count"/> rows of <typeparamref name="T"/> by <paramref name="order"/> that <paramref name="where"/> finds and nobody
    /// else holds. Nobody else holds or changes them until the transaction ends.
    /// </summary>
    internal IQueryable<T> HoldFree<T>(DbContext context, string where, string order, int count, params object[] values) where T : class =>
        context.Set<T>().FromSqlRaw(Sql(SelectFree(Table<T>(context), where, order, count)), values);

    private static string Table<T>(DbContext context) => $"\"{context.Model.FindEntityType(typeof(T))!.GetTableName()}\"";

    /// <summary>The rows of <typeparamref name="T"/> that belong to the workflows <paramref name="ids"/>, by its columns Partition and Actor.</summary>
    internal virtual IQueryable<T> OfWorkflows<T>(DbContext context, string[] ids) where T : class
    {
        var workflows = context.Set<StoredActor>().Where(workflow => ids.Contains(workflow.Id));
        return context.Set<T>().Where(row => workflows.Any(workflow =>
            workflow.Partition == EF.Property<int>(row, nameof(JournalEntryEntity.Partition)) &&
            workflow.Id == EF.Property<string>(row, nameof(JournalEntryEntity.Actor))));
    }

    /// <summary>The messages, for a query that finds the pending ones of a partition by the time at which they are due.</summary>
    internal virtual IQueryable<StoredMessage> MessagesByDue(DbContext context) => context.Set<StoredMessage>();

    /// <summary>The messages, for a query that finds the pending ones of a workflow.</summary>
    internal virtual IQueryable<StoredMessage> MessagesByTarget(DbContext context) => context.Set<StoredMessage>();

    /// <summary>The messages, for a query that finds the pending commands of an operator for a workflow. It may leave out all others.</summary>
    internal virtual IQueryable<StoredMessage> CommandsByTarget(DbContext context) => context.Set<StoredMessage>();

    /// <summary>Whether nodes reach each other through a table, because the database can't notify its clients.</summary>
    internal virtual bool HasNodeSignals => false;

    /// <summary>Whether several hosts can share the database, and with it groups of partitions behind the ordinary ones.</summary>
    internal virtual bool HasPartitionGroups => true;

    /// <summary>Whether a query can take the first rows for each row of another table.</summary>
    internal virtual bool CanLimitPerRow => true;

    /// <summary>The statements that make the queries of a transaction seek by key and keep their plans, on a database that would choose otherwise.</summary>
    protected virtual string KeepPlans => "";

    /// <summary>The statement that makes the database end a transaction whose client is gone, on one that would keep it open.</summary>
    protected virtual string LimitIdleTime => "";

    /// <summary>Prepares a connection of the host for the engine's part in its transaction. Its pool gets it back as it was.</summary>
    internal virtual void Borrow(DbConnection connection) { }

    /// <summary>
    /// The query for the usable indexes of the worker assignments, as <see cref="InstalledIndex"/>. What differs from an index that EF creates
    /// for its columns, such as another order or collation, shows in the text of the columns.
    /// </summary>
    internal abstract string WorkerAssignmentIndexes { get; }

    /// <param name="Columns">The columns, separated by a comma and a space, and " WHERE " with the condition of a filtered index.</param>
    internal sealed record InstalledIndex(string Name, string Columns, bool Unique);

    /// <summary>Refuses a connection on which the database would not keep the store's promises, whatever the store's format is.</summary>
    internal virtual Task RequireSafeConnectionAsync(ActorDb db, CancellationToken token) => Task.CompletedTask;

    /// <summary>Begins a transaction whose queries all see the store as it is at the first one.</summary>
    internal abstract ValueTask<DbTransaction> BeginSnapshotAsync(DbConnection connection, CancellationToken token);

    /// <summary>Ends what <see cref="BeginSnapshotAsync"/> began. The connection is as it was before.</summary>
    internal virtual ValueTask EndSnapshotAsync(DbConnection connection, DbTransaction snapshot) => snapshot.DisposeAsync();

    /// <summary>
    /// The first query of a snapshot: the time of the database, in Unix milliseconds. It refuses a store of another format.
    /// </summary>
    /// <param name="keepPlans">Whether the snapshot's queries keep one plan, whatever their parameters are.</param>
    internal virtual async Task<long> ReadSnapshotTimeAsync(ActorDb db, bool keepPlans, CancellationToken token)
    {
        try
        {
            var stamp = (await db.Database.SqlQueryRaw<SnapshotStamp>(Sql($"""
                {LimitIdleTime}{(keepPlans ? KeepPlans : "")}SELECT "StoreSchema", "MessageProtocol", "JournalCodec", {Clock} AS "Now"
                FROM "{StoreVersionEntity.Table}" WHERE "Id" = {StoreVersionEntity.MarkerId}
                """)).ToListAsync(token)).SingleOrDefault();
            StoreFormat.RequireCurrent(stamp?.StoreSchema, stamp?.MessageProtocol, stamp?.JournalCodec);
            return stamp!.Now;
        }
        catch (DbException error) when (StoreFormat.MissingTable(error))
        {
            throw new StoreFormatException("The engine store version marker table is missing.", error);
        }
    }

    private sealed record SnapshotStamp(int StoreSchema, int MessageProtocol, int JournalCodec, long Now);

    /// <summary>Begins a transaction in which each query sees what is committed by then.</summary>
    /// <param name="readOnly">Whether the transaction writes nothing.</param>
    internal virtual Task<IDbContextTransaction> BeginAsync(ActorDb db, bool readOnly, CancellationToken token) =>
        db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);

    /// <summary>Begins such a transaction on a store of this format, which does not change until the transaction ends.</summary>
    internal async Task<IDbContextTransaction> BeginHoldingFormatAsync(ActorDb db, bool readOnly, CancellationToken token)
    {
        var transaction = await BeginAsync(db, readOnly, token);
        try
        {
            await HoldFormatAsync(db, token);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    /// <summary>Refuses a store of another format, and keeps the format from changing until the transaction ends.</summary>
    internal abstract Task<StoreHead> HoldFormatAsync(ActorDb db, CancellationToken token);

    /// <summary>The same, and finds the workflows with these <paramref name="actors"/> or <paramref name="references"/>.</summary>
    internal virtual async Task<IReadOnlyList<WorkerRoot>> HoldFormatAndFindAsync(ActorDb db, string[] actors, string[] references, CancellationToken token)
    {
        await HoldFormatAsync(db, token);
        await using var engine = Open(db);
        return await OwnedWorkflows.FindAsync(engine, actors, references, token);
    }

    /// <summary>Holds the format in one query, which holds the version as <paramref name="hint"/> after the table or <paramref name="ending"/> says.</summary>
    protected async Task<StoreHead> HoldFormatAsync(ActorDb db, string hint, string ending, CancellationToken token)
    {
        try
        {
            var head = (await db.Database.SqlQueryRaw<HeldFormat>(Sql($"""
                {LimitIdleTime}SELECT version."StoreSchema", version."MessageProtocol", version."JournalCodec", {Clock} AS "Now", issuer."Key", issuer."PartitionCount"
                FROM "{StoreVersionEntity.Table}" version {hint} LEFT JOIN "elsa_engine_reference_issuer" issuer ON issuer."Singleton" = 1
                WHERE version."Id" = {StoreVersionEntity.MarkerId} {ending}
                """)).ToListAsync(token)).SingleOrDefault();
            StoreFormat.RequireCurrent(head?.StoreSchema, head?.MessageProtocol, head?.JournalCodec);
            return new(head!.Now, head.Key is null ? null : new(head.Key, head.PartitionCount!.Value));
        }
        catch (DbException error) when (StoreFormat.MissingTable(error))
        {
            throw new StoreFormatException("The engine store version marker table is missing.", error);
        }
    }

    private sealed record HeldFormat(int StoreSchema, int MessageProtocol, int JournalCodec, long Now, byte[]? Key, int? PartitionCount);

    /// <summary>Holds names that need not be rows, such as the key of an event, until the transaction ends.</summary>
    internal abstract Task LockKeysAsync(ActorDb db, string[] keys, CancellationToken token);

    /// <summary>The time of the database, in Unix milliseconds.</summary>
    internal Task<long> ReadTimeAsync(ActorDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<long>(Sql($"SELECT {Clock} AS \"Value\"")).SingleAsync(token);

    /// <summary>
    /// Gives messages that are about to be added their place behind all others, on a database that does not number every new row itself.
    /// </summary>
    internal virtual Task NumberAsync(DbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token) => Task.CompletedTask;

    /// <summary>
    /// Adds messages behind all others, and saves everything else that changed in <paramref name="context"/>. A workflow gets its messages in the
    /// order of <paramref name="messages"/>.
    /// </summary>
    internal virtual async Task SaveMessagesAsync(DbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token)
    {
        await NumberAsync(context, messages, token);
        context.AddRange(messages);
        await context.SaveChangesAsync(token);
    }

    /// <summary>
    /// The same for a database that numbers every new row when it gets it. EF sends the rows of one save in any order, so each save has at most
    /// one message for a workflow.
    /// </summary>
    protected static async Task SaveMessagesInOrderAsync(DbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token)
    {
        var places = messages.GroupBy(message => message.Target).SelectMany(own => own.Select((message, place) => (message, place)))
            .ToLookup(row => row.place, row => row.message);
        // The order between workflows does not matter.
        for (var place = 0; place < Math.Max(1, places.Count); place++)
        {
            context.AddRange(places[place]);
            await context.SaveChangesAsync(token);
        }
    }

    /// <summary>What the list keeps of a workflow's header.</summary>
    internal RootListHeader ReadListHeader(string header)
    {
        var read = ReadRootListHeader(header);
        return read with { Type = ToDocument(read.Type), Labels = ToDocument(read.Labels) };
    }

    /// <summary><paramref name="json"/> as a JSON column can keep it.</summary>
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

    /// <summary>
    /// The tenant's listed workflows of one type, each with its <paramref name="label"/>, or null when it has no such label.
    /// The label is JSON (<see cref="ReadLabel"/>), so labels are the same only when each character is: a database can ignore
    /// spaces at the end of a text, but this one ends with a bracket.
    /// </summary>
    internal IQueryable<ListedLabel> ListedLabels(DbContext context, string tenant, string type, string label) =>
        context.Database.SqlQueryRaw<ListedLabel>(Sql($"""
            SELECT "Reference", {Label} AS "Label" FROM "elsa_engine_actor_list" WHERE "Tenant" = {"{1}"} AND "Type" = {Document("{2}")}
            """), LabelName(label), tenant, ToDocument(DurableKeyJson.Write(type)));

    /// <summary>The value of a label from <see cref="ListedLabels"/>.</summary>
    internal virtual string ReadLabel(string label) => DurableKeyJson.Read<KeyValuePair<string, string>>(label).Value;

    /// <summary>The label in "Labels" that {0} names, as JSON text. Labels that differ only in case stay apart.</summary>
    protected abstract string Label { get; }

    /// <summary>What {0} holds to find a label by its name. In a column of text, that is how the label starts.</summary>
    protected virtual string LabelName(string label) => $$"""{"Key":{{DurableKeyJson.Write(label)}},""";

    /// <summary>A parameter that holds JSON, as the database compares it with a JSON column.</summary>
    protected virtual string Document(string parameter) => parameter;

    internal sealed class ListedLabel
    {
        public required string Reference { get; init; }
        public required string? Label { get; init; }
    }
}
