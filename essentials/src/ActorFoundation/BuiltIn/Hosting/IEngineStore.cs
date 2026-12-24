using Kernel.Foundation.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kernel.Foundation.Hosting;

/// <summary>
/// A place where the engine can keep its state. A host selects one by <see cref="Name"/>. A provider brings its own settings,
/// such as a connection string, when it is registered.
/// </summary>
public interface IEngineStoreProvider
{
    /// <summary>The name that selects this provider. Case is ignored.</summary>
    string Name { get; }

    /// <summary>Creates the store of one host. It does not connect yet.</summary>
    IEngineStore Create(EngineStoreHost host);
}

/// <summary>The host that opens an engine store.</summary>
/// <param name="Node">The host's unique owner name.</param>
/// <param name="ActorType">The actor type that the store serves.</param>
/// <param name="ScheduleActorType">The actor type of schedules.</param>
/// <param name="PublisherScope">The tenant whose published Events go to standalone sources, when this host serves them.</param>
public sealed record EngineStoreHost(string Node, string ActorType, string ScheduleActorType, BoundScope? PublisherScope)
{
    /// <summary>The tenant whose local worker will use the store, when configured.</summary>
    public BoundScope? WorkerScope { get; init; }
}

/// <summary>
/// One engine store as a host uses it. Call <see cref="InstallAsync"/> before every other operation except <see cref="PrepareAsync"/>.
/// </summary>
public interface IEngineStore
{
    /// <summary>Whether several hosts can use this store at the same time.</summary>
    bool TakesSeveralHosts { get; }

    /// <summary>Creates or checks the store's schema and writes a new store's starting rows. It can run again.</summary>
    Task PrepareAsync(CancellationToken token);

    /// <summary>Prepares the store and opens it. <paramref name="protectRootStart"/> runs before each published start is admitted.</summary>
    Task InstallAsync(ProtectRootStartAsync protectRootStart, CancellationToken token);

    /// <summary>The store's clock, in Unix milliseconds.</summary>
    ValueTask<long> ReadClockAsync(CancellationToken token);

    /// <summary>Opens ingress, reads and retention for the host's actor type.</summary>
    ValueTask<EngineStoreAccess> OpenAsync(CancellationToken token);

    /// <summary>Opens ingress that also takes operator commands which <paramref name="authorize"/> allows.</summary>
    Task<IIngress> OpenOperatorsAsync(Func<BoundScope, ActorRef, string, bool> authorize, CancellationToken token);

    IProtectedRootStarts BindPublishedStarts(BoundScope scope);
    IPreparedRootStartHandoff BindPreparedStarts(BoundScope scope);
    Task<RootStartProof> ConfirmPreparedStartAsync(BoundScope scope, ActorRef actor, string issuance, CancellationToken token);
    Task<int> PrunePreparedStartsAsync(BoundScope scope, CancellationToken token);
    ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(BoundScope scope, ActorRef actor, string issuance, CancellationToken token);

    IEventStartAdmissions BindEventStarts(BoundScope scope);
    IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope);

    IScheduleRootControls BindScheduleControls();
    ValueTask<IScheduleOccurrenceAdmissions> OpenScheduleOccurrencesAsync(BoundScope scope, CancellationToken token);

    /// <summary>Creates what runs the actors of this store in the host, not started yet.</summary>
    IEngineOwner CreateOwner(EngineOwnerSettings settings);
}

/// <summary>An engine store that can write in the Runtime store's transaction when both use the same connection.</summary>
public interface ITransactionSharingEngineStore : IEngineStore
{
    /// <summary>The connection string of this store, or null until <see cref="UseConnection"/> gives it one.</summary>
    string? ConnectionString { get; }

    /// <summary>Gives a store that was configured without a connection string the Runtime store's. Call it before the store is prepared.</summary>
    void UseConnection(string connectionString);

    /// <summary>How long a published start's receipt answers a repeated operation. Read it after the store is installed.</summary>
    TimeSpan PublishedStartDeduplicationWindow { get; }

    /// <summary>Published starts that commit in the transaction that <paramref name="protect"/> opens.</summary>
    IProtectedRootStarts BindAtomicPublishedStarts(BoundScope scope, ProtectAndAdmitRootStartAsync protect);
}

/// <summary>What a host reads and admits through an opened engine store.</summary>
public sealed record EngineStoreAccess(IIngress Ingress, IActorReads Reads, IActorRetentionPolicies RetentionPolicies,
    Func<BoundScope, ActorRef, string, CancellationToken, ValueTask<Admission>> AdmitRetentionDelete)
{
    /// <summary>Whether the store commits job admissions for an attached worker that acquires execution slots separately.</summary>
    public bool AssignmentBackedJobAdmission { get; init; }
}

/// <summary>Runs the actors of an engine store for the lifetime of a host.</summary>
public interface IEngineOwner : IHostedService, IAsyncDisposable;

/// <param name="Actor">The actor to run.</param>
/// <param name="Schedule">The schedule actor, when the host serves schedules.</param>
/// <param name="ProtectChildBirths">Runs before a turn that starts children commits.</param>
/// <param name="InlineStarts">The host's local starts. <see cref="InlineRootRequests.CommitOwners"/> says how many owners to run.</param>
/// <param name="RetentionWindow">How long a finished actor is kept.</param>
/// <param name="EndProcess">Ends the process when a stuck owner cannot be stopped.</param>
public sealed record EngineOwnerSettings(IActorType Actor, IActorType? Schedule, ProtectChildBirthsAsync ProtectChildBirths,
    InlineRootRequests InlineStarts, Func<ActorHeader, TimeSpan?> RetentionWindow, Action<string> EndProcess, ILoggerFactory Logs)
{
    /// <summary>One routing policy shared by all owners of this host when it runs local jobs.</summary>
    public Kernel.Durable.LocalWorkerPolicy? LocalWorker { get; init; }
}
