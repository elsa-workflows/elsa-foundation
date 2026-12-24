using Kernel.Foundation.Hosting;
using System.Text.Json;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Kernel.EntityFramework;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

/// <summary>Creates a store the way a host does: the EF migrations first, then the rows only a host knows.</summary>
internal static class ProductStore
{
    private static readonly EfMigrateOptions Migrate = new() { Policy = EfMigratePolicy.AutoMigrate };

    /// <summary>The store a PostgreSQL host opens for workflow runs.</summary>
    internal static KernelDb OpenPostgres(DbContextOptions<KernelDb> options, bool protectsStarts = false) =>
        PostgresPreviewHosting.CreateShippedContext(options, WorkflowActor.WorkflowActor.ActorType, protectsStarts);

    /// <summary>Binds partition 0 of a new owner and returns the adapter its worker runs <paramref name="actor"/> through.</summary>
    internal static async Task<ActorAdapter> BindOwnerAsync(EfStore store, Contract.IActorType actor, CancellationToken token,
        Func<Contract.ActorHeader, TimeSpan?>? retentionWindow = null)
    {
        await store.PrepareOwnerAsync(token);
        var (roots, _) = await store.BindWorkerPartitionAsync(0, token);
        return Adapter(store, roots, actor, retentionWindow);
    }

    internal static ActorAdapter Adapter(EfStore store, EfStore.WorkerRoots roots, Contract.IActorType actor,
        Func<Contract.ActorHeader, TimeSpan?>? retentionWindow = null) =>
        new(store.WorkerHeaders(roots), actor, store.RootSelfIssuer, store.RootJobHandle,
            rootTimedJobClock: store.ReadRootTimedJobPublicationTimeAsync, retentionWindow: retentionWindow, rootHeldReplies: true,
            rootTerminalOutputLimit: EfStore.RootContentBytes);

    /// <summary>The turn that applies an admitted creator, as the worker of an owner bound to its partition would save it.</summary>
    internal static TurnCommit Birth(string tenant, string reference, Message creator, string state, string entries,
        InstanceStatus status = InstanceStatus.Running)
    {
        var start = creator.Start!;
        var header = new FoundationHeaderChange("", new Dictionary<string, string>());
        var row = new InstanceRow(creator.Target.Id, start.Model, start.Definition, status, "null", 1, null, History: start.History,
            Creation: 1, StartIntent: CreationProtocol.Fingerprint(start, creator.Kind, creator.Payload)).WithFoundationState(state) with
        {
            FoundationDispatchHeader = new(tenant, reference, header),
            NextJobGeneration = 0
        };
        return new(row.Id, row, null, [creator.InboxKey], [], [], [], [], entries, Unsubscribe: status != InstanceStatus.Running)
            { FoundationHeader = header };
    }

    /// <summary>A message a turn sends to its own actor, remembered as issued by that turn the way the runner does.</summary>
    internal static Message SelfSend(EfStore store, string actor, long revision, int ordinal, string kind, string? payload, long? due = null)
    {
        var id = FoundationSelfSend.Issue(store.RootSelfIssuer!.Handle, CreationProtocol.Origin(actor, 1), revision, ordinal, due);
        var message = FoundationSelfSend.Create(actor, 1, id, kind, payload, due);
        FoundationSelfSend.RememberIssuance(message, revision, ordinal);
        return message;
    }

    internal static async Task PrepareAsync(KernelDb db, CancellationToken token, int partitions = 1)
    {
        var connection = db.Database.GetConnectionString() ?? throw new InvalidOperationException("The store has no connection string.");
        if (db.Database.IsNpgsql()) await ActorFoundationMigrations.ApplyPostgreSqlAsync(connection, Migrate, cancellationToken: token);
        else await MigrateSqliteAsync(connection, token);
        await EfStore.PrepareMigratedStoreAsync(db, partitions, token);
    }

    internal static async Task PrepareAsync(Func<KernelDb> open, CancellationToken token, int partitions = 1)
    {
        await using var db = open();
        await PrepareAsync(db, token, partitions);
    }

    /// <summary>Public reads of an installed PostgreSQL store.</summary>
    internal static async Task<RootReads> OpenReadsAsync(EfStore store, Func<KernelDb> open, CancellationToken token, int pageSize = 64) =>
        new(store, await new PostgresRootAdmission(open, TimeSpan.Zero).OpenJournalCursorAsync(token), pageSize);

    /// <summary>Public ingress of an installed PostgreSQL store whose caller may use the authorized operator commands.</summary>
    internal static PostgresRootIngress OpenIngress(Func<KernelDb> open, string actorType, Func<Contract.BoundScope, Contract.ActorRef, bool> authorizeTerminate,
        Func<Contract.BoundScope, Contract.ActorRef, bool>? authorizeDelete = null, (Requests Requests, string Node, Func<long> Clock)? heldOperators = null) =>
        new(new(open, TimeSpan.FromHours(1)), actorType, authorizeTerminate, authorizeDelete, heldOperators);

    /// <summary>The text of a journal entry that holds a string, or an empty string for any other entry.</summary>
    internal static string Decode(Contract.JournalEntry entry)
    {
        using var document = JsonDocument.Parse(entry.Entry);
        return document.RootElement.ValueKind == JsonValueKind.String ? document.RootElement.GetString()! : "";
    }

    /// <summary>Records which schedule actor the store belongs to, as the first owner to start does.</summary>
    internal static async Task BindScheduleOwnerAsync(Func<KernelDb> open, string scheduleActorType, CancellationToken token)
    {
        await using var db = open();
        await RootScheduleOwnerMode.BindAsync(db, scheduleActorType, token);
    }

    /// <summary>Prepares the file this composition owns and binds the composition to it.</summary>
    internal static Task InstallAsync(this SqliteEmbeddedFoundation foundation, CancellationToken token) =>
        foundation.PrepareStoreAsync(MigrateSqliteAsync, token);

    internal static Task InstallSqliteAsync(string path, string actorType, bool protectsStarts, CancellationToken token) =>
        SqliteEmbeddedHosting.PrepareStoreAsync(path, actorType, protectsStarts, publisherScope: null, MigrateSqliteAsync, token);

    internal static Task MigrateSqliteAsync(string connection, CancellationToken token) =>
        ActorFoundationMigrations.ApplySqliteAsync(connection, Migrate, token);
}
