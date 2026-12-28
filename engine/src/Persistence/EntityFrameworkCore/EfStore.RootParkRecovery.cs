namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    private async Task<PreparedRoot?> PrepareRootParkRecoverAsync(WorkerRoot root, TurnCommit turn, CancellationToken token)
    {
        var command = turn.FoundationRootOperator!;
        var rearms = turn.FoundationRootTimerRearms;
        if (turn.Row is not { FoundationDispatchHeader: { } header } row || turn.Expected is not { } expected || turn.Journal is null ||
            command.Operator is not { RootParkMark: { } mark, RootParkWindow: >= 0, RootParkFacts: { } facts } || turn.Done is not [var key] ||
            key != command.InboxKey || !root.Owns(key) || command.Target.Id != root.Actor || command.TargetCreation != 1 ||
            turn.Consumed.Count + turn.Sent.Count + turn.Unsubscribed.Count != 0 || turn.Held is { Count: > 0 } ||
            turn != new TurnCommit(root.Actor, row, expected, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed,
                turn.Journal, Held: turn.Held) { FoundationRootOperator = command, FoundationRootTimerRearms = rearms })
            throw RootShape();
        var recovered = !turn.Journal.StartsWith("""{"Outcome":"refused",""", StringComparison.Ordinal);
        if (!recovered && turn.Subscribed.Count != 0) throw RootShape();
        if (rearms is not null && !recovered) throw RootShape();
        var retriesFailed = facts.RestoresFailedDelivery(command.Operator);
        if (recovered && command.Operator.RecoverMode == ParkRecoveryMode.Retry && !retriesFailed) throw RootShape();
        if (recovered ? row.Status != InstanceStatus.Running || facts.Mark != mark || !facts.Page.Fits || turn.Journal != Json.Write(
                new { Outcome = "recovered", Operation = command.Id, Restored = facts.Page.Rows + (retriesFailed ? 1 : 0), Cleared = facts.Consumed - (retriesFailed ? 1 : 0), AlreadyRearmed = 0 })
            : !new[] { "target", "selection", "clearing", "plan", "page", "failed-delivery" }.Any(reason => turn.Journal == Json.Write(new { Outcome = "refused", Operation = command.Id, Reason = reason })))
            throw RootShape();

        var current = await ReadFirstRootAsync(root.Tenant, root.Reference, token);
        if (current?.Revision != expected || recovered && (current.Suspended || facts.Revision != expected) ||
            current.Status != (recovered ? InstanceStatus.Faulted : row.Status)) return null;
        var next = WorkerRow(root, current) with
        {
            Status = row.Status, Revision = checked(expected + 1), Fault = recovered ? null : current.Fault,
            Jobs = recovered ? facts.RemainingJobs : current.Jobs, FoundationDispatchHeader = header
        };
        if (row != next || header.Tenant != root.Tenant || header.Reference != root.Reference ||
            header.Header.TypeData != current.TypeData || header.Header.Labels.Count != current.Labels.Count ||
            current.Labels.Any(pair => !header.Header.Labels.TryGetValue(pair.Key, out var value) || pair.Value != value))
            throw RootShape();
        command = WithoutParkFacts(command);
        QualifiedRootCheckpoint checkpoint = recovered
            ? new RootParkRecover(root, expected, command, RootSelfIssuer, rearms ?? [], facts.RemainingJobs,
                retriesFailed ? facts.FailedInput : null, retriesFailed ? null : facts.FailedInput)
            : current.Status == InstanceStatus.Running
                ? new RecoveredParkRefusal(root, expected, command, current.Suspended, AuthoredWithholding(root, current), RootSelfIssuer)
                : new RootParkedRefusal(root, expected, command, null, RootSelfIssuer);
        return new(new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal), checkpoint);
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
