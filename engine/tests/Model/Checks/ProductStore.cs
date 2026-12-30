using Elsa.Workflows.Engine.Actors;
using System.Text.Json;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>Creates a store the way a host does: the EF migrations first, then the rows only a host knows.</summary>
internal static class ProductStore
{
    private static readonly EfMigrateOptions Migrate = new() { Policy = EfMigratePolicy.AutoMigrate };

    /// <summary>The store that a host opens for workflow runs.</summary>
    internal static EngineDb OpenServer(DbContextOptions<EngineDb> options) =>
        ServerHosting.CreateContext(options, Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.ActorType);

    /// <summary>Binds a new owner and returns the adapter its worker runs <paramref name="actor"/> through.</summary>
    internal static async Task<StoreProbe.BoundOwner> BindOwnerAsync(ComposedStore store, ActorCore.IActorType actor, CancellationToken token)
    {
        await store.PrepareOwnerAsync(token);
        return Adapter(store, store.BindWorkerNode(actor, null), actor);
    }

    internal static StoreProbe.BoundOwner Adapter(ComposedStore store, StoreProbe.Binding owner, ActorCore.IActorType actor) =>
        store.Adapter(owner, actor);

    internal static async Task PrepareAsync(EngineDb db, CancellationToken token, int partitions = 1, int groups = 0)
    {
        var connection = db.Database.GetConnectionString() ?? throw new InvalidOperationException("The store has no connection string.");
        if (!db.Database.IsSqlite()) await ServerDatabase.MigrateAsync(connection, Migrate, token);
        else await MigrateSqliteAsync(connection, token);
        await db.PrepareMigratedStoreAsync(partitions, token, groups);
    }

    internal static async Task PrepareAsync(Func<EngineDb> open, CancellationToken token, int partitions = 1, int groups = 0)
    {
        await using var db = open();
        await PrepareAsync(db, token, partitions, groups);
    }

    /// <summary>Public reads of an installed store.</summary>
    internal static async Task<RootReads> OpenReadsAsync(ComposedStore store, Func<EngineDb> open, CancellationToken token, int pageSize = 64) =>
        store.OpenRootReads(await new RootAdmission(open, TimeSpan.Zero).OpenJournalCursorAsync(token), pageSize);

    /// <summary>Public ingress of an installed store whose caller may use the authorized operator commands.</summary>
    internal static ServerRootIngress OpenIngress(Func<EngineDb> open, string actorType, Func<ActorCore.BoundScope, ActorCore.ActorRef, bool> authorizeTerminate,
        Func<ActorCore.BoundScope, ActorCore.ActorRef, bool>? authorizeDelete = null, (HeldOperatorRequests Requests, string Node, Func<long> Clock)? heldOperators = null) =>
        new(new(open, TimeSpan.FromHours(1)), actorType, authorizeTerminate, authorizeDelete, heldOperators);

    /// <summary>The text of a journal entry that holds a string, or an empty string for any other entry.</summary>
    internal static string Decode(ActorCore.JournalEntry entry)
    {
        using var document = JsonDocument.Parse(entry.Entry);
        return document.RootElement.ValueKind == JsonValueKind.String ? document.RootElement.GetString()! : "";
    }

    /// <summary>Records which schedule actor the store belongs to, as the first owner to start does.</summary>
    internal static async Task BindScheduleOwnerAsync(Func<EngineDb> open, string scheduleActorType, CancellationToken token)
    {
        await using var db = open();
        await using var engine = db.Open();
        await RootScheduleOwnerMode.BindAsync(engine, scheduleActorType, token);
    }

    /// <summary>Prepares the file this composition owns and binds the composition to it.</summary>
    internal static Task InstallAsync(this SqliteEmbeddedFoundation foundation, CancellationToken token) =>
        foundation.PrepareStoreAsync(MigrateSqliteAsync, token);

    internal static Task InstallSqliteAsync(string path, string actorType, CancellationToken token) =>
        SqliteEmbeddedHosting.PrepareStoreAsync(path, actorType, publisherScope: null, MigrateSqliteAsync, token);

    internal static Task MigrateSqliteAsync(string connection, CancellationToken token) =>
        EngineMigrations.ApplyAsync("Sqlite", connection, Migrate, cancellationToken: token);
}
