using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredWait = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Kernel.EntityFramework;

/// <summary>The messages of <paramref name="workflow"/>, whose row the transaction holds. What changes here is saved with the workflow.</summary>
internal sealed class WorkflowInbox(KernelDb db, ActorFoundationDbContext engine, StoredActor workflow)
{
    internal IQueryable<StoredMessage> Messages { get; } = engine.Set<StoredMessage>()
        .Where(row => row.Partition == workflow.Partition && row.Target == workflow.Id && row.EventMatch == null);

    /// <summary>The messages from outside and from the workflow itself that nobody has settled. The results of its jobs are not among them.</summary>
    private IQueryable<StoredMessage> Pending =>
        Messages.Where(row => (row.InboxScope == InboxKey.FoundationOccurrenceScope || row.InboxScope == RootSelfScope) && !row.Done);

    /// <summary>
    /// Settles the first messages that are due, in the order in which they arrived, and returns them. They must be exactly
    /// <paramref name="expected"/>: null when they are not, and the caller then rolls back.
    /// </summary>
    /// <param name="commandsOnly">Whether the running workflow takes nothing but commands now. A parked workflow decides that itself.</param>
    internal async Task<Message[]?> SettleDueAsync(string reference, IReadOnlyList<InboxKey> expected, Message[]? envelopes,
        FoundationSelfIssuer? issuer, bool commandsOnly, CancellationToken token)
    {
        if (expected.Count == 0) return [];
        var due = (workflow.ParkAt is null ? TakenByRunning(commandsOnly) : TakenByParked()).Where(row => row.Due <= db.FencedAt);
        if (expected.Any(key => key.Id.StartsWith(ChildCascadePrefix(reference), StringComparison.Ordinal)))
            due = due.Where(row => row.Start == RootChildCascadeWire);

        var rows = await due.OrderBy(row => row.Seq).Take(expected.Count).ToListAsync(token);
        if (issuer is null && rows.Any(row => row.InboxScope == RootSelfScope)) return null;
        var messages = rows.Select(row => DecodeRootInput(db, ToKernel(row), reference, issuer)).ToArray();
        if (!SameInputs(messages, expected) || messages.Any(message => message.TargetCreation != 1) ||
            envelopes is not null && !messages.SequenceEqual(envelopes)) return null;
        rows.ForEach(row => Settle(engine, row));
        return messages;
    }

    /// <summary>Settles one command and saves that at once. False when it is not the first message that <paramref name="root"/> takes now.</summary>
    internal static async Task<bool> SettleCommandAsync(KernelDb db, WorkerRoot root, Message command, FoundationSelfIssuer? issuer, bool commandsOnly,
        CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await HeldWorkflow.HoldAsync(db, engine, root, token) is { } workflow &&
            await new WorkflowInbox(db, engine, workflow.Row).SettleDueAsync(root.Reference, [command.InboxKey], [command], issuer, commandsOnly, token) is not null &&
            await workflow.TrySaveAsync(token);
    }

    /// <summary>A message from outside stays, without its content, until a repeated one can no longer arrive.</summary>
    internal static void Settle(ActorFoundationDbContext engine, StoredMessage row)
    {
        if (row.KeepUntil is null) engine.Remove(row);
        else (row.Done, row.Payload, row.Start, row.ReplyTo) = (true, null, null, null);
    }

    /// <summary>Adds a message from outside, behind all others.</summary>
    internal async Task AddAsync(StoredMessage row, CancellationToken token)
    {
        (row.Partition, row.Target) = (workflow.Partition, workflow.Id);
        engine.Add(row);
        await EngineDialect.For(db).NumberAsync(engine, row, token);
    }

    /// <summary>
    /// Keeps the messages on which a workflow failed or that arrived after it, so that a recovery can deliver them again.
    /// False when one of them is not pending any more.
    /// </summary>
    internal async Task<bool> KeepAsync(string reference, IReadOnlyList<Message> messages, ParkKeepReason reason, FoundationSelfIssuer? issuer,
        CancellationToken token)
    {
        foreach (var group in messages.GroupBy(ParkStorageScope))
        {
            var ids = group.Select(ParkStorageId).ToArray();
            var rows = await Messages.Where(row => row.InboxScope == group.Key && !row.Done && row.Due <= db.FencedAt && ids.Contains(row.Id)).ToListAsync(token);
            if (!ParkInputsMatch(rows.Select(row => DecodeRootInput(db, ToKernel(row), reference, issuer, timed: true)), group)) return false;
            rows.ForEach(row => Keep(row, reason));
        }
        return true;
    }

    internal static void Keep(StoredMessage row, ParkKeepReason reason) => (row.Done, row.Trial, row.KeptBy) = (true, 0, (short)reason);

    /// <summary>
    /// Lets the owner read the commands that name the park, and the messages about its parent and children, again. What it decided on them
    /// no longer holds once the park has changed.
    /// </summary>
    internal Task ReadAgainAfterParkAsync(CancellationToken token) =>
        Pending.Where(row => row.InboxScope == InboxKey.FoundationOccurrenceScope &&
                (row.Id.StartsWith(OperatorEnvelope.OccurrencePrefix) && row.Start!.Contains(ParkInCommand) || row.Start!.StartsWith(ChildWirePrefix)))
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Seen, 0).SetProperty(row => row.Trial, 0), token);

    /// <summary>Lets the owner read these commands again. False when one of them is not pending any more.</summary>
    internal async Task<bool> ReturnAsync(string[] commands, CancellationToken token) => commands.Length == 0 ||
        await Pending.Where(row => row.InboxScope == InboxKey.FoundationOccurrenceScope && commands.Contains(row.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Seen, 0), token) == commands.Length;

    private IQueryable<StoredMessage> TakenByRunning(bool commandsOnly)
    {
        // A workflow that takes no messages still takes an operator's command, and its parent's request to end.
        if (commandsOnly)
            return Pending.Where(row => row.Id.StartsWith(OperatorEnvelope.OccurrencePrefix) ||
                row.Kind == Kinds.Terminate && row.Start!.StartsWith(RootChildInputPrefix) && row.Sender == workflow.Parent);
        if (workflow.ParkGeneration == 0) return Pending;
        // The messages that the last recovery released go before all others.
        var released = Pending.Where(row => row.ReleasedBy == workflow.ParkGeneration);
        return Pending.Where(row => row.ReleasedBy == workflow.ParkGeneration || !released.Any());
    }

    /// <summary>
    /// A parked workflow takes commands, and keeps what arrives without a caller that waits for an answer. What its parent and children send stays
    /// pending, except the parent's request to end: it takes that one when it can end at once.
    /// </summary>
    private IQueryable<StoredMessage> TakenByParked()
    {
        if (workflow.ParkClearing is not null) return Pending.Where(row => row.Id.StartsWith(OperatorEnvelope.OccurrencePrefix));
        var canEnd = workflow.Jobs is null || workflow.ParkJobResult is not null || workflow.ParkLiveJob is not null;
        var waits = engine.Set<StoredWait>().Where(wait => wait.Actor == workflow.Id);
        return Pending.Where(row => row.Id.StartsWith(OperatorEnvelope.OccurrencePrefix) ||
            row.ReplyTo == null && (row.Start == null || !row.Start.StartsWith(ChildWirePrefix) ||
                canEnd && row.Kind == Kinds.Terminate && row.Start.StartsWith(RootChildInputPrefix) && row.Sender == workflow.Parent && !waits.Any()));
    }

    // The decoders still read the rows of KernelDb.
    internal static MessageEntity ToKernel(StoredMessage row) => new()
    {
        Id = row.Id, InboxScope = row.InboxScope, JobGeneration = row.JobGeneration, EventMatch = row.EventMatch, Seq = row.Seq,
        Partition = row.Partition, Target = row.Target, Kind = row.Kind, Payload = row.Payload, Sender = row.Sender, Start = row.Start,
        Due = row.Due, Seen = row.Seen, Attempts = row.Attempts, Trial = row.Trial, KeepUntil = row.KeepUntil, Done = row.Done, ReplyTo = row.ReplyTo
    };
}
