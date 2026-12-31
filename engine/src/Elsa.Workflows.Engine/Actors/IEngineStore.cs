using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;
using JobWorkerSettings = Elsa.Workflows.Engine.Durable.JobWorkerSettings;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// A place where the engine can keep its state. A host selects one by <see cref="Name"/>. A provider brings its own settings,
/// such as a connection string, when it is registered.
/// </summary>
/// <remarks>
/// The store that a provider creates is experimental in Elsa 4.0 (<see cref="IEngineStore"/>). A provider can only be
/// written in this repository for now: a store also needs types that are internal to the engine.
/// </remarks>
public interface IEngineStoreProvider
{
    /// <summary>The name that selects this provider. Case and surrounding spaces are ignored.</summary>
    string Name { get; }

    /// <summary>Creates the store of one host. It does not connect yet.</summary>
    IEngineStore Create(EngineStoreHost host);
}

/// <summary>The host that opens an engine store.</summary>
/// <param name="Node">The host's unique owner name.</param>
/// <param name="ActorType">The actor type that the store serves.</param>
/// <param name="ScheduleActorType">The actor type of schedules.</param>
/// <param name="PublisherScope">The tenant whose published Events go to standalone sources, when this host serves them.</param>
/// <param name="TenantRequestsPerSecond">
/// How many starts one tenant may send this host per second, and separately how many messages. All owners of the host share it.
/// </param>
public sealed record EngineStoreHost(string Node, string ActorType, string ScheduleActorType, BoundScope? PublisherScope,
    int TenantRequestsPerSecond)
{
    /// <summary>
    /// The partition groups that this host serves beside the ordinary partitions. A store of several hosts gets their partitions when it is
    /// prepared; a store of one host ignores groups.
    /// </summary>
    public IReadOnlyList<PartitionGroup> Groups { get; init; } = [];

    /// <summary>Says in which of the <see cref="Groups"/> a start runs. Without it every start goes to the ordinary partitions.</summary>
    public SelectStartGroup? SelectGroup { get; init; }

    internal void RequireOwner(EngineOwnerSettings settings)
    {
        // JobWorkers routes by schedule key even on a host that does not start a schedule actor.
        if (ActorType == ScheduleActorType)
            throw new ArgumentException("The primary and schedule actor keys must be distinct.", nameof(ScheduleActorType));
        ContributionRule.Validate(settings.Actor, settings.Schedule, WorkflowContributions.Supported);
        if (settings.Actor.Type != ActorType)
            throw new ArgumentException("The primary actor must match the store's configured actor type.", nameof(settings));
        if (settings.InlineStarts.ActorType != ActorType)
            throw new ArgumentException("Inline starts must target the store's configured actor type.", nameof(settings));
        if (settings.Schedule is not { } schedule) return;
        if (schedule.Type != ScheduleActorType)
            throw new ArgumentException("The schedule actor must match the store's configured schedule type.", nameof(settings));
        if (schedule is IActorContributions)
            throw new NotSupportedException("The schedule actor has no workflow contribution bindings.");
    }
}

/// <summary>
/// One engine store as a host uses it. Call <see cref="InstallAsync"/> before every other operation except <see cref="PrepareAsync"/>.
/// </summary>
/// <remarks>
/// Experimental in Elsa 4.0: it may change in a minor release, together with the storage contract behind it
/// (<see cref="Elsa.Actors.Durable.IWorkerStore"/>).
/// </remarks>
[Experimental("ELSAEXP001")]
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

    /// <summary>
    /// Takes <paramref name="exclusiveKey"/> (<see cref="Elsa.Actors.Core.StartSpec.ExclusiveKey"/>) for an actor that was started without it. Returns the
    /// active actor that holds the key, or null when <paramref name="actor"/> holds it now. The same actor can ask again.
    /// </summary>
    Task<ActorRef?> ClaimExclusiveKeyAsync(BoundScope scope, ActorRef actor, string exclusiveKey, CancellationToken token);

    IEventStartAdmissions BindEventStarts(BoundScope scope);
    IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope);

    IScheduleRootControls BindScheduleControls();
    ValueTask<IScheduleOccurrenceAdmissions> OpenScheduleOccurrencesAsync(BoundScope scope, CancellationToken token);

    /// <summary>Creates what runs the actors of this store in the host, not started yet.</summary>
    IEngineOwner CreateOwner(EngineOwnerSettings settings);
}

/// <summary>An engine store that can write in the Runtime store's transaction when both use the same connection.</summary>
/// <remarks>
/// Experimental in Elsa 4.0: it may change in a minor release. A store in another database than the Runtime store cannot share
/// its transaction.
/// </remarks>
[Experimental("ELSAEXP001")]
public interface ITransactionSharingEngineStore : IEngineStore
{
    /// <summary>The connection string of this store, or null until <see cref="UseConnection"/> gives it one.</summary>
    string? ConnectionString { get; }

    /// <summary>Gives a store without a connection string one: the shell's, or else the Runtime store's. Call it before the store is prepared.</summary>
    void UseConnection(string connectionString);

    /// <summary>How long a published start's receipt answers a repeated operation. Read it after the store is installed.</summary>
    TimeSpan PublishedStartDeduplicationWindow { get; }

    /// <summary>Published starts that commit in the transaction that <paramref name="protect"/> opens.</summary>
    IProtectedRootStarts BindAtomicPublishedStarts(BoundScope scope, ProtectAndAdmitRootStartAsync protect);
}

/// <summary>What a host reads and admits through an opened engine store.</summary>
public sealed record EngineStoreAccess(IIngress Ingress, IActorReads Reads, IActorRetentionPolicies RetentionPolicies);

/// <summary>Runs the actors of an engine store for the lifetime of a host.</summary>
public interface IEngineOwner : IHostedService, IAsyncDisposable
{
    /// <summary>
    /// Runs the job of a <see cref="Elsa.Actors.Durable.JobOffer"/> on this host, unless the offer was used before or ended. Returns when the attempt is over,
    /// whatever its result. Fails without using the offer when this host cannot run the job.
    /// </summary>
    /// <param name="abandon">Gives the job back, so that it is offered again.</param>
    Task RunJobAsync(string reference, CancellationToken abandon);
}

/// <summary>One of the owners that a host runs. They share the host's job workers.</summary>
internal interface IEngineNode : IHostedService, IAsyncDisposable;

/// <param name="Actor">The actor to run.</param>
/// <param name="Schedule">The schedule actor, when the host serves schedules.</param>
/// <param name="ProtectChildBirths">Runs before a turn that starts children commits.</param>
/// <param name="InlineStarts">The host's local starts. <see cref="InlineRootRequests.CommitOwners"/> says how many owners to run.</param>
/// <param name="EndProcess">Ends the process when a stuck owner cannot be stopped.</param>
/// <param name="Jobs">How the host runs background jobs, of its own actors and of those that other hosts own.</param>
public sealed record EngineOwnerSettings(IActorType Actor, IActorType? Schedule, ProtectChildBirthsAsync ProtectChildBirths,
    InlineRootRequests InlineStarts, Action<string> EndProcess, ILoggerFactory Logs, JobWorkerSettings Jobs);
