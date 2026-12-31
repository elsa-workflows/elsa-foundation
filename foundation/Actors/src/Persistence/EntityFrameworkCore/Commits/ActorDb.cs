using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>Opens the mapped store on the connection and transaction held by the actor writer.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public abstract partial class ActorDb(DbContextOptions options) : DbContext(options)
{
    /// <summary>How many rows fit, how many bytes they take, and whether these are all rows of the query.</summary>
    protected internal static async Task<(int Rows, long Bytes, bool Complete)> MeasurePageAsync(IQueryable<long> sizes, int maxRows, long maxBytes, CancellationToken token)
    {
        var (rows, bytes) = (0, 0L);
        foreach (var size in await sizes.Take(maxRows + 1).ToListAsync(token))
        {
            if (rows > 0 && (rows == maxRows || bytes + size > maxBytes)) return (rows, bytes, false);
            (rows, bytes) = (rows + 1, bytes + size);
        }
        return (rows, bytes, true);
    }

    protected abstract DbContext CreateStoreContext();

    protected DbContext OpenProjection() => EngineDialect.For(this).Open(this);
    protected Task<long> ReadTimeAsync(CancellationToken token) => EngineDialect.For(this).ReadTimeAsync(this, token);
    protected IQueryable<T> HoldShared<T>(DbContext context, string where, params object[] values) where T : class =>
        EngineDialect.For(this).HoldShared<T>(context, where, values);
    protected IQueryable<T> Hold<T>(DbContext context, string where, params object[] values) where T : class =>
        EngineDialect.For(this).Hold<T>(context, where, values);
    protected IQueryable<T> HoldFree<T>(DbContext context, string where, string order, int count, params object[] values) where T : class =>
        EngineDialect.For(this).HoldFree<T>(context, where, order, count, values);
    protected string AddEventHorizon => EngineDialect.For(this).AddEventHorizon;
    protected static string? SubscriptionTenant(SubscriptionRow wait) => wait.Tenant;

    protected virtual Task InstallHostAsync(bool create, CancellationToken token) => Task.CompletedTask;

    protected async Task PrepareStoreAsync<TMarker>(int partitions, int groups, CancellationToken token) where TMarker : class
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(partitions);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(partitions, FoundationRootCreator.MaxPartitions);
        var dialect = EngineDialect.For(this);
        await using var transaction = await dialect.BeginAsync(this, readOnly: false, token);
        await dialect.RequireSafeConnectionAsync(this, token);
        await StoreFormat.RequireStoredAsync(this, token);
        await using var engine = dialect.Open(this);
        // One host prepares at a time. The next one then has to see what the previous one wrote.
        await dialect.Hold<TMarker>(engine, "\"Id\" = {0}", StoreVersionEntity.MarkerId).AsNoTracking().SingleAsync(token);
        await WorkerAssignmentIndexCheck.RequireInstalledAsync(this, token);
        var create = await StoreIssuer.InstallIfEmptyAsync(this, engine, partitions, token);
        await InstallHostAsync(create, token);
        var ordinary = (await StoreIssuer.ReadAsync(this, token)).PartitionCount;
        await StoreIssuer.RequirePartitionsAsync(dialect, engine, ordinary, token);
        await StoreIssuer.AddGroupsAsync(this, dialect, ordinary, groups, token);
        await transaction.CommitAsync(token);
    }

    public Task DeliverAsync(DbContext context, IEnumerable<InboxRow> rows, CancellationToken token) =>
        TargetTransaction.SendAsync(this, context, [.. rows.Select(TargetTransaction.ToMessage)], token);

    protected virtual void ValidateScheduleControl(RootAdmissionWire.StoredScheduleControl control, string operation, string kind, string? payload) =>
        throw new StoreException(Failure.Definite, "The selected host does not support schedule control.");

    internal void RequireScheduleControl(RootAdmissionWire.StoredScheduleControl control, string operation, string kind, string? payload) =>
        ValidateScheduleControl(control, operation, kind, payload);

    internal DbContext OpenStoreContext() => CreateStoreContext();

    /// <summary>The root issuer's key, read for a commit that shares the transaction of the caller of its starts.</summary>
    internal byte[]? SharedInlineIssuerKey { get; set; }

    /// <summary>The database's time at which the open commit's fence held.</summary>
    internal long FencedAt { get; set; }
    internal ContributionBindings? Contributions { get; set; }

    internal List<RetiredReply>? RetiredReplies { get; set; }

    /// <summary>The partitions whose inbox the open transaction wrote where their owner cannot see it. Whoever commits
    /// tells those owners (<see cref="OwnerWake"/>); otherwise they find the rows at their next periodic poll.</summary>
    internal HashSet<int> InboxWrites { get; } = [];

    /// <summary>The jobs that the open transaction gives to the host that commits.</summary>
    internal List<StartedJob> StartedJobs { get; } = [];
    internal DbSet<StoreVersionEntity> StoreVersions => Set<StoreVersionEntity>();
    public DbSet<PartitionEntity> Partitions => Set<PartitionEntity>();
    public DbSet<NodeEntity> Nodes => Set<NodeEntity>();
    public DbSet<InstanceEntity> Instances => Set<InstanceEntity>();
    public DbSet<MessageEntity> Messages => Set<MessageEntity>();
    public DbSet<SubscriptionEntity> Subscriptions => Set<SubscriptionEntity>();
    public DbSet<JournalEntity> Journal => Set<JournalEntity>();

    // EF migrations create the tables from the host's model. This model describes how the store's own queries and statements see them.
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<StoreVersionEntity>().ToTable(StoreVersionEntity.Table);
        model.Entity<PartitionEntity>(e =>
        {
            e.ToTable("elsa_engine_partition");
            e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Backlog);
        });
        model.Entity<NodeEntity>(e =>
        {
            e.ToTable("elsa_engine_node");
            e.Property(n => n.LagMs);
        });
        model.Entity<InstanceEntity>().ToTable("elsa_engine_actor");
        model.Entity<MessageEntity>().ToTable("elsa_engine_message").HasKey(m => new { m.Id, m.InboxScope });
        model.Entity<SubscriptionEntity>().ToTable("elsa_engine_subscription").HasKey(s => new { s.Key, s.Actor, s.Wait });
        model.Entity<JournalEntity>().ToTable("elsa_engine_journal").HasKey(j => new { j.Partition, j.Position });
    }
}
