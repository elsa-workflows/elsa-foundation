using Elsa.Actors.Nodes;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>The host services and store bindings for a server owner.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record ServerOwnerOptions
{
    public required LoopOptions Loops { get; init; }
    public required int Partitions { get; init; }
    public required Action<string> EndProcess { get; init; }
    public Action<Exception>? OnFault { get; init; }
    public ActorCore.IActorType? AuxiliaryActor { get; init; }
    public ProtectChildBirthsAsync? ProtectChildBirths { get; init; }
    public InlineRootRequests? InlineStarts { get; init; }
    public QualifiedWorkerResults? WorkerResults { get; init; }
    public ActorJobHost? Jobs { get; init; }
    public RootAdmissionPressure? Pressure { get; init; }
    public required IReplyTransport Replies { get; init; }
    public HeldRootRequests? Held { get; init; }
    public ServerReplies? RequestEdge { get; init; }
    public OwnerWake? OwnerWake { get; init; }
    public required bool ProtectsRootStarts { get; init; }
    public string? WakeConnection { get; init; }
    public required Func<Action<Exception>, CancellationToken, Task> Maintain { get; init; }
    public required IReadOnlyList<ContributionMapping> Mappings { get; init; }
    public required JournalProjection Projection { get; init; }

    // The wake connection can contain credentials. Keep it out of the generated record display.
    public override string ToString() => nameof(ServerOwnerOptions);
}
