using System.Linq.Expressions;
using System.Text.Json;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EfStore;
using RecoverMode = Elsa.Actors.Core.RecoverMode;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredWait = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Reads what a parked workflow keeps, for the operator's command that resumes, ends or deletes it. Everything that changes what the workflow
/// keeps also raises its revision. So the revision is read first, and a commit at that revision needs to compare nothing else.
/// </summary>
internal sealed class ParkReader(EngineDb db, EngineDbContext engine, StoredActor workflow)
{
    private static readonly Expression<Func<StoredMessage, long>> StoredSize = row => (long)EngineDbContext.ByteCount(row.Id) +
        EngineDbContext.ByteCount(row.Kind) + EngineDbContext.ByteCount(row.Start ?? "") + EngineDbContext.ByteCount(row.Payload ?? "");

    private readonly WorkflowInbox _inbox = new(db, engine, workflow);

    private FoundationParkMark? Mark => workflow is { ParkAt: { } at, ParkRevision: { } revision } ? new(revision, at) : null;

    /// <summary>Adds to each command on a parked workflow what that workflow keeps now.</summary>
    internal static async Task<Polled> WithParkFactsAsync(EngineDb db, Polled polled, FoundationSelfIssuer? issuer, CancellationToken token)
    {
        if (!polled.Messages.Any(item => NeedsFacts(item.Message))) return polled;
        await using var engine = EngineDialect.For(db).Open(db);
        var messages = new List<Stored>(polled.Messages.Count);
        foreach (var item in polled.Messages)
            messages.Add(NeedsFacts(item.Message) ? item with { Message = await WithParkFactsAsync(db, engine, item.Message, issuer, token) } : item);
        return polled with { Messages = messages };
    }

    /// <summary>
    /// Whether an operator can recover the workflow: by delivering the message on which it failed again, or by going on without it. A workflow
    /// that failed at its start has no state to go on from. Either way, one commit has to settle everything that arrived since.
    /// </summary>
    internal static async Task<bool> CanRecoverAsync(EngineDb db, string tenant, string reference, FoundationParkMark mark, RecoverMode mode,
        CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await FindAsync(db, engine, tenant, reference, mark, token) is { } park && (await ReadPageAsync(park.Arrived, token)).Fits &&
            mode switch
            {
                RecoverMode.Retry => await park.ReadFailedDeliveryAsync(token) is not null,
                RecoverMode.Resume => await park.CanGoOnAsync(token),
                _ => false
            };
    }

    /// <summary>
    /// The one message on which the workflow failed, when it can be delivered again. A batch cannot, and neither can a call that waits for an
    /// answer. A start can: its caller already heard that it failed, and nothing else brings the workflow back.
    /// </summary>
    internal static async Task<FoundationFailedParkDelivery?> ReadFailedDeliveryAsync(EngineDb db, string tenant, string reference, FoundationParkMark mark,
        CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await FindAsync(db, engine, tenant, reference, mark, token) is { } park ? await park.ReadFailedDeliveryAsync(token) : null;
    }

    private static bool NeedsFacts(Message message) => message.Operator?.RootParkMark is not null || IsRootChildTerminate(message);

    private static async Task<Message> WithParkFactsAsync(EngineDb db, EngineDbContext engine, Message message, FoundationSelfIssuer? issuer,
        CancellationToken token)
    {
        var workflow = await ReadAsync(engine, message.Target.Id, message.Target.Partition, token);
        var park = workflow is null ? null : new ParkReader(db, engine, workflow);
        var command = message.Operator;
        if (command is null)
        {
            // A parent's request to end names no park.
            if (park?.Mark is null) return message;
            command = new(null) { RootParkMark = park.Mark, RootParkWindow = (long)TimeSpan.FromHours(1).TotalMilliseconds };
        }
        var facts = park?.Mark is null ? new FoundationRootParkFacts(null, workflow?.Revision ?? 0, new(0, 0, true))
            : message.Kind == Kinds.Recover ? await park.ReadForRecoveryAsync(command, issuer, token)
            : await park.ReadForEndAsync(message, command, token);
        return message with { Operator = command with { RootParkFacts = facts } };
    }

    private static async Task<ParkReader?> FindAsync(EngineDb db, EngineDbContext engine, string tenant, string reference, FoundationParkMark mark,
        CancellationToken token)
    {
        var birth = await engine.Set<RootBirthEntity>().Where(row => row.Tenant == tenant && row.Reference == reference)
            .Select(row => new { row.Actor, row.Partition }).SingleOrDefaultAsync(token);
        if (birth is null || await ReadAsync(engine, birth.Actor, birth.Partition, token) is not { } workflow) return null;
        var park = new ParkReader(db, engine, workflow);
        return park.Mark == mark ? park : null;
    }

    private static Task<StoredActor?> ReadAsync(EngineDbContext engine, string actor, int partition, CancellationToken token) =>
        engine.Set<StoredActor>().Where(row => row.Id == actor && row.Partition == partition && !row.Retired)
            .Select(row => new StoredActor
            {
                Id = row.Id, Partition = row.Partition, Reference = row.Reference, Parent = row.Parent, Revision = row.Revision, Suspended = row.Suspended,
                Jobs = row.Jobs, Children = row.Children, CustomHandles = row.CustomHandles, ParkAt = row.ParkAt, ParkRevision = row.ParkRevision,
                ParkJobResult = row.ParkJobResult, ParkClearing = row.ParkClearing, ParkCleared = row.ParkCleared
            })
            .SingleOrDefaultAsync(token);

    private IQueryable<StoredMessage> Arrived => _inbox.Kept.Where(row => row.KeptBy == (short)ParkKeepReason.Arrived);

    private async Task<FoundationRootParkFacts> ReadForRecoveryAsync(FoundationOperatorCommand command, FoundationSelfIssuer? issuer,
        CancellationToken token)
    {
        var page = await ReadPageAsync(Arrived, token);
        var facts = new FoundationRootParkFacts(Mark, workflow.Revision, page)
        {
            Clearing = workflow.ParkClearing, RemainingJobs = JobMessages.WithoutFailed(workflow.Jobs, workflow.Id, workflow.ParkJobResult)
        };
        if (workflow.ParkClearing is not null || !page.Fits) return facts;

        facts = facts with
        {
            Consumed = await _inbox.Kept.CountAsync(row => row.KeptBy == (short)ParkKeepReason.Consumed, token) + (workflow.ParkJobResult is null ? 0 : 1),
            Timers = issuer is null ? null : await ReadTimersAsync(issuer, token),
            FailedAtStart = issuer is not null && await KeepsStartAsync(issuer, token),
            FailedInput = await ReadFailedDeliveryAsync(token)
        };
        // A job whose result is delivered again is still waited for.
        return facts.RestoresFailedDelivery(command) ? facts with { RemainingJobs = workflow.Jobs } : facts;
    }

    private async Task<FoundationRootParkFacts> ReadForEndAsync(Message message, FoundationOperatorCommand command, CancellationToken token)
    {
        var page = await ReadPageAsync(_inbox.Kept, token);
        // The result on which the workflow failed is not in the inbox any more, but goes with the last page.
        if (page.Fits && workflow.ParkJobResult is not null) page = page with { Rows = page.Rows + 1 };
        return new(Mark, workflow.Revision, page)
        {
            Outstanding = await HasOutstandingWorkAsync(message.Kind == Kinds.Terminate && !command.RootThenDelete, token),
            Residue = await _inbox.HasOtherWorkAsync(token), Clearing = workflow.ParkClearing, Cleared = workflow.ParkCleared ?? 0,
            ProtectionRefusals = page.Fits && command.RootParkClear && message.Kind == Kinds.Delete && workflow.ParkClearing == message.Id
                ? await CountProtectionRefusalsAsync(message.Id, token) : 0
        };
    }

    /// <summary>Whether the workflow still has work that its end cannot settle. An end settles the jobs and children of a workflow that has a parent.</summary>
    private async Task<bool> HasOutstandingWorkAsync(bool ends, CancellationToken token)
    {
        var settles = ends && workflow.Parent is not null;
        return (workflow.Jobs is not null || workflow.Children is not null) && !settles || workflow.CustomHandles is not null ||
            await engine.Set<StoredWait>().AnyAsync(wait => wait.Actor == workflow.Id, token);
    }

    /// <summary>How often this deletion could not read whether something protects the workflow, since it began to clear what the workflow keeps.</summary>
    private Task<int> CountProtectionRefusalsAsync(string operation, CancellationToken token)
    {
        var refusal = FoundationRootParkFacts.ProtectionRefusal(operation);
        var journal = engine.Set<JournalEntryEntity>().Where(row => row.Partition == workflow.Partition && row.Actor == workflow.Id);
        var beginnings = journal.Where(row => row.Entries.StartsWith("{\"Outcome\":\"clearing\","));
        return journal.CountAsync(row => row.Entries == refusal && row.Revision > beginnings.Max(began => began.Revision), token);
    }

    /// <summary>How many of <paramref name="kept"/> one commit can settle: as many as fit, and always the first.</summary>
    private static async Task<FoundationParkPage> ReadPageAsync(IQueryable<StoredMessage> kept, CancellationToken token)
    {
        var page = await BoundedPage.MeasureAsync(kept.OrderBy(row => row.Seq).Select(StoredSize), InMemoryStore.ParkPageLimit, ParkRecoveryCredit.LimitBytes,
            token);
        return new(page.Rows, page.Bytes, page.Complete);
    }

    /// <summary>The timers that a recovery keeps: the pending ones, and those that went off while the workflow was parked. Null when they are too many.</summary>
    private async Task<IReadOnlyList<Message>?> ReadTimersAsync(FoundationSelfIssuer issuer, CancellationToken token)
    {
        var timers = _inbox.Messages.Where(row => row.InboxScope == RootSelfScope && row.Kind == RootSelfTimerWire && (!row.Done || row.KeptBy != null));
        var sizes = await timers.Take(InMemoryStore.MaxRestoreWaits + 1).Select(StoredSize).ToListAsync(token);
        if (sizes.Count == 0) return [];
        if (sizes.Count > InMemoryStore.MaxRestoreWaits || sizes.Sum(size => size + InMemoryStore.RestoreWaitAllowance) > InMemoryStore.MaxRestoreBytes)
            return null;
        var rows = await timers.AsNoTracking().ToListAsync(token);
        return rows.ConvertAll(row => DecodeRootSelf(WorkflowInbox.ToEngine(row), issuer));
    }

    private async Task<bool> CanGoOnAsync(CancellationToken token) =>
        !workflow.Suspended && workflow.ParkClearing is null &&
        await engine.Set<StoredActor>().AnyAsync(row => row.Id == workflow.Id && row.Partition == workflow.Partition && row.StateWire != null, token);

    private Task<bool> KeepsStartAsync(FoundationSelfIssuer issuer, CancellationToken token)
    {
        var start = FailedStart.Key(issuer, workflow.Id).Id;
        return _inbox.Kept.AnyAsync(row => row.Id == start && row.InboxScope == RootSelfScope, token);
    }

    private async Task<FoundationFailedParkDelivery?> ReadFailedDeliveryAsync(CancellationToken token)
    {
        if (workflow.Suspended || workflow.ParkClearing is not null) return null;
        var failed = await _inbox.Messages.Where(row => row.Done && row.KeptBy == (short)ParkKeepReason.Consumed).Take(2).AsNoTracking().ToListAsync(token);
        if (failed is not [{ ReplyTo: null } row]) return null;

        // What the workflow sent to itself (its failed start too), the result of its job, and what its parent or child sent can always be delivered again.
        var isFromOutside = row.InboxScope == InboxKey.FoundationOccurrenceScope && row.Sender is null;
        var direct = isFromOutside ? InspectDirect(row) : null;
        if (isFromOutside && direct is null || row.InboxScope == RootPublicEventTicket.Scope) return null;
        // The operator's command carries this digest, so that it cannot deliver another message than the one the operator saw.
        var proof = FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new
        {
            row.Id, row.InboxScope, row.Seq, row.Kind, row.Start, row.Payload, row.Sender, row.Due, row.KeepUntil, row.Target
        }));
        return new(row.Id, row.InboxScope, proof, direct?.EventWait?.Key, direct?.EventWait?.Wait, direct?.Operation);
    }

    /// <summary>The header of a message from outside that can be delivered again, or null when this one can't.</summary>
    private RootAdmissionWire.StoredDirect? InspectDirect(StoredMessage row)
    {
        if (row is not { Start: { } header, Sender: null, KeepUntil: not null } || DirectRows.IsHeld(header) ||
            !DirectRows.IsDirect(header)) return null;
        try
        {
            var direct = DirectRows.InspectReplayable(header, workflow.Reference!, row.Id, row.Kind, row.Due);
            return direct.ScheduleControl is null ? direct : null;
        }
        catch (Exception error) when (error is StoreException or JsonException)
        {
            // The workflow can still be resumed without it.
            return null;
        }
    }
}
