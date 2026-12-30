using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    // The polled envelope carries the Park facts read with it; the stored row does not.
    [return: NotNullIfNotNull(nameof(message))]
    internal static Message? WithoutParkFacts(Message? message) => message?.Operator is { RootParkFacts: not null } command
        ? message with { Operator = command with { RootParkFacts = null } } : message;

    // A Terminate that names the park, and whose kept messages fit one page, ends the workflow in one commit. A larger park is cleared page
    // by page, and the page that leaves nothing ends the workflow. A Delete clears the same way. Its end deletes the workflow, which is
    // another command, or keeps it for a protected one: failed, and suspended as it was, but no longer parked.
    private async Task<PreparedRoot?> PrepareParkEndAsync(WorkerRoot root, TurnCommit turn, EndParkedActor end, CancellationToken token)
    {
        var command = end.Operator;
        var parentTerminate = IsRootChildTerminate(command);
        var settled = parentTerminate ? turn.Consumed : turn.Done;
        if (turn.Row is not { Retired: false, FoundationDispatchHeader: { Terminal: null } header } row ||
            turn.Expected is not { } expected || settled is not [var key] || key != command.InboxKey || !root.Owns(key) ||
            turn.Consumed.Count + turn.Done.Count != 1 ||
            !OperatorEnvelope.IsOccurrence(key) && !parentTerminate || command.Target.Id != root.Actor || command.TargetCreation != 1 ||
            command is not { Kind: Kinds.Terminate or Kinds.Delete, Operator: { RootParkMark: { } mark, RootParkWindow: >= 0, RootParkFacts: { } facts } } ||
            (command.ReplyTo is not null) != command.Operator.RootHeldReply || facts.Mark != mark ||
            (facts.Outstanding || (command.Kind == Kinds.Delete || command.Operator.RootThenDelete) && facts.Residue) && !command.Operator.RootParkClear ||
            facts.Clearing != (command.Operator.RootParkClear ? command.Id : null) || command.Operator.RootParkClear && command.ReplyTo is not null)
            throw RootShape();
        var ends = facts.Page.Fits;
        var discards = ends && command.Kind == Kinds.Delete;
        // A one-page Delete checked protection at its Open, so only a clearing's last page discards.
        if (row is not { Status: InstanceStatus.Cancelled or InstanceStatus.Faulted } || (row.Status == InstanceStatus.Cancelled) != (ends && !discards) ||
            discards && !command.Operator.RootParkClear ||
            ends && !discards && row.Suspended || turn.Journal is null != (!ends && command.Operator.RootParkClear) ||
            turn != new TurnCommit(root.Actor, row, expected, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed,
                turn.Journal, Unsubscribe: ends, Held: turn.Held)
                {
                    Command = end, FoundationRootChildSends = turn.FoundationRootChildSends,
                    FoundationCascade = turn.FoundationCascade
                } ||
            turn.Sent.Count + turn.Subscribed.Count + turn.Unsubscribed.Count != 0 || turn.Held is { Count: > 0 })
            throw RootShape();
        var current = await ReadFirstRootAsync(root.Tenant, root.Reference, token);
        if (current is not { Status: InstanceStatus.Faulted, TerminalRevision: null } || current.Revision != expected || facts.Revision != expected)
            return null;
        if (parentTerminate && (current.Parent is null || current.Parent != command.Sender || command.SenderCreation != 1)) return null;
        var sends = turn.FoundationRootChildSends;
        var attached = !discards && current.Parent is not null && command.Kind == Kinds.Terminate;
        var endsAttached = attached && ends;
        RootChildEffects? effects = null;
        if (endsAttached)
        {
            if (sends?.LastOrDefault() != FoundationChildNotice.Create(row, null, final: true)) throw RootShape();
            effects = PrepareRootChildEffects(root, row, sends!) ?? throw RootShape();
        }
        else if (sends is not null) throw RootShape();
        if (endsAttached && (current.Children is not null || current.Jobs is not null))
        {
            if (turn.FoundationCascade is not { Input: null } cascade ||
                !JobRegistry.Read(current.Jobs).SequenceEqual(cascade.Entries.Jobs)) throw RootShape();
            var pagesJobs = !cascade.Entries.Jobs.IsEmpty;
            if (!cascade.Entries.Children.IsEmpty)
                effects = WithPendingChildCascade(root, row, current, cascade, effects, pagesJobs);
            else if (current.Children is not null) throw RootShape();
            if (pagesJobs)
                effects = WithPagedRootJobs(root, row, cascade.Entries, effects);
        }
        else if (turn.FoundationCascade is not null) throw RootShape();
        if (row != WorkerRow(root, current) with
            {
                Status = row.Status, Suspended = ends && !discards ? false : current.Suspended, Revision = checked(expected + 1), Fault = row.Fault,
                FoundationDispatchHeader = header, Children = endsAttached ? null : current.Children,
                Jobs = endsAttached ? null : current.Jobs
            } || header.Tenant != root.Tenant || header.Reference != root.Reference || header.Header.TypeData != current.TypeData ||
            header.Header.Labels.Count != current.Labels.Count ||
            current.Labels.Any(pair => !header.Header.Labels.TryGetValue(pair.Key, out var value) || pair.Value != value))
            throw RootShape();
        return new(new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal),
            new RootParkedTerminate(root, expected, WithoutParkFacts(command), facts.Page.Rows, ends, effects, RootSelfIssuer));
    }

    /// <summary>
    /// Clears what a parked workflow keeps, and ends the workflow when that is all of it (<paramref name="Ends"/>). Otherwise it clears the first
    /// <paramref name="Page"/> messages, and the next command clears more.
    /// </summary>
    internal sealed record RootParkedTerminate(WorkerRoot Root, long Expected, Message Command, int Page, bool Ends, RootChildEffects? ChildEffects,
        FoundationSelfIssuer? SelfIssuer) : QualifiedRootCheckpoint(checked(Expected + 1))
    {
        internal override Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token) => ParkEndWriter.TrySaveAsync(db, this, token);
    }
}
