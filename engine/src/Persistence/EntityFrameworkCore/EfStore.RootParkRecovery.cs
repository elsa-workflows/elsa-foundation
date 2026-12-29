namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    private async Task<PreparedRoot?> PrepareRootParkRecoverAsync(WorkerRoot root, TurnCommit turn, RecoverParkedActor recover, CancellationToken token)
    {
        var command = recover.Operator;
        if (turn.Row is not { Status: InstanceStatus.Running, FoundationDispatchHeader: { } header } row || turn.Expected is not { } expected || turn.Journal is null ||
            command.Operator is not { RootParkMark: { } mark, RootParkWindow: >= 0, RootParkFacts: { Page.Fits: true } facts } || facts.Mark != mark ||
            turn.Done is not [var key] || key != command.InboxKey || !root.Owns(key) || command.Target.Id != root.Actor || command.TargetCreation != 1 ||
            turn.Consumed.Count + turn.Sent.Count + turn.Unsubscribed.Count != 0 || turn.Held is { Count: > 0 } ||
            turn != new TurnCommit(root.Actor, row, expected, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed,
                turn.Journal, Held: turn.Held) { Command = recover, FoundationRootOperator = command })
            throw RootShape();
        var retriesFailed = facts.RestoresFailedDelivery(command.Operator);
        if (command.Operator.RecoverMode == ParkRecoveryMode.Retry && !retriesFailed) throw RootShape();

        var current = await ReadFirstRootAsync(root.Tenant, root.Reference, token);
        if (current is not { Status: InstanceStatus.Faulted, Suspended: false } || current.Revision != expected || facts.Revision != expected) return null;
        var next = WorkerRow(root, current) with
        {
            Status = InstanceStatus.Running, Revision = checked(expected + 1), Fault = null, Jobs = facts.RemainingJobs, FoundationDispatchHeader = header
        };
        if (row != next || header.Tenant != root.Tenant || header.Reference != root.Reference ||
            header.Header.TypeData != current.TypeData || header.Header.Labels.Count != current.Labels.Count ||
            current.Labels.Any(pair => !header.Header.Labels.TryGetValue(pair.Key, out var value) || pair.Value != value))
            throw RootShape();
        return new(new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal),
            new RootParkRecover(root, expected, WithoutParkFacts(command), RootSelfIssuer, recover.Rearms, facts.RemainingJobs,
                retriesFailed ? facts.FailedInput : null, retriesFailed ? null : facts.FailedInput));
    }

    /// <summary>
    /// Resumes a parked workflow. <paramref name="Retried"/> is the message on which it failed, when the operator asked to deliver it again, and
    /// otherwise <paramref name="Skipped"/> is. <paramref name="Jobs"/> are the jobs that go on.
    /// </summary>
    internal sealed record RootParkRecover(WorkerRoot Root, long Expected, Message Command, FoundationSelfIssuer? SelfIssuer,
        IReadOnlyList<ParkTimerRecipe> Rearms, string? Jobs, FoundationFailedParkDelivery? Retried, FoundationFailedParkDelivery? Skipped)
        : QualifiedRootCheckpoint(checked(Expected + 1))
    {
        internal override Task<bool> BindCheckpointAsync(EngineDb db, CancellationToken token) => RecoveryWriter.TrySaveAsync(db, this, token);
    }
}
