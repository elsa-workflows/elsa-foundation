using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Nodes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Persistence.PostgreSql;

/// <summary>Runs one PostgreSQL Core Preview node for the lifetime of its application host.</summary>
internal sealed class PostgresPreviewHostedService : IEngineNode
{
    private readonly NodeHostedService _service;

    /// <summary>Creates a hosted PostgreSQL preview node.</summary>
    /// <param name="logger">Each fault the node or this service records about its stop is logged once, at Error: a lost
    /// fence or a drain fault, a dispose that returned at its bound, and a fault of the shutdown itself. Once a deadline has
    /// killed the drain, an error recorded later (by an operation the kill interrupted, possibly after the stop returned) is
    /// logged at Warning, beside the kill's own Warning. A <see cref="StopAsync"/> that joins a stop already under way kills
    /// nothing: its deadline ends only its own wait.</param>
    /// <param name="requests">The held callers the node answers, on a store with held replies (<see cref="PostgresPreviewHosting.StartAsync"/>).</param>
    /// <param name="auxiliaryActor">A second, distinct actor that the same node owns.</param>
    /// <param name="protectChildBirths">Protects every prepared child birth before its parent's checkpoint commits.</param>
    /// <param name="inlineStarts">The starts this node may run before their first commit.</param>
    public PostgresPreviewHostedService(Func<KernelDb> create, string node, IActorType actor, Action<string> endProcess,
        LoopOptions? options = null, ILogger<PostgresPreviewHostedService>? logger = null, PostgresDirectRequests? requests = null,
        IActorType? auxiliaryActor = null, ProtectChildBirthsAsync? protectChildBirths = null, InlineRootRequests? inlineStarts = null)
    {
        ArgumentNullException.ThrowIfNull(endProcess);
        if (auxiliaryActor is not null) Elsa.Workflows.Engine.Durable.ActorAdapter.RequireAuxiliaryActor(actor, auxiliaryActor);
        if (requests is not null && requests.Node != node)
            throw new ArgumentException($"The held callers wait for node '{requests.Node}', and this node is '{node}'.", nameof(requests));

        _service = new NodeHostedService("PostgreSQL preview", node, endProcess, (options ?? new LoopOptions()).DisposeDeadline,
            (fault, escalate, token) =>
            {
                if (StartNode is { } start) return start(fault, token);
                Elsa.Workflows.Engine.Durable.IReplyTransport? replies = requests;
                if (replies is not null && ObserveReplies is { } observe) replies = observe(replies);
                return PostgresPreviewHosting.StartAsync(create, node, actor, escalate, options, token, fault, replies,
                    auxiliaryActor: auxiliaryActor, protectChildBirths: protectChildBirths, inlineStarts: inlineStarts,
                    localRequests: requests, jobWorkers: JobWorkers);
            }, logger);
    }

    /// <summary>Confirms an exact protected child using the same installed store as the owner.</summary>
    public static ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(Func<KernelDb> create, BoundScope scope,
        ActorRef child, string issuance, CancellationToken cancellationToken = default) =>
        EfStore.ConfirmRootChildBirthAsync(create, scope, child, issuance, cancellationToken);

    internal Func<Action<Exception>, CancellationToken, Task<RuntimeNode>>? StartNode { get; init; }
    /// <summary>Runs the background jobs of this store. Set it before the start.</summary>
    internal Elsa.Workflows.Engine.Durable.JobWorkers? JobWorkers { get; set; }
    internal Func<Elsa.Workflows.Engine.Durable.IReplyTransport, Elsa.Workflows.Engine.Durable.IReplyTransport>? ObserveReplies { get; init; }
    internal Action? AfterNodeStop { get => _service.AfterNodeStop; init => _service.AfterNodeStop = value; }
    internal void NodeFault(Exception fault) => _service.NodeFault(fault);

    /// <summary>The grace the deadline's kill gets to end the stop before the process policy runs.</summary>
    public static readonly TimeSpan KillGrace = NodeHostedService.KillGrace;

    /// <summary>The shutdown fault, if any, or the last fault recorded by the node.</summary>
    public Exception? LastError => _service.LastError;

    public Task StartAsync(CancellationToken cancellationToken) => _service.StartAsync(cancellationToken);

    /// <summary>Stops the node. An owning caller's deadline kills the drain. A joining caller's deadline ends its wait.</summary>
    public Task StopAsync(CancellationToken cancellationToken) => _service.StopAsync(cancellationToken);

    /// <summary>Stops the node and kills an unfinished drain at <see cref="LoopOptions.DisposeDeadline"/>.</summary>
    public ValueTask DisposeAsync() => _service.DisposeAsync();
}
