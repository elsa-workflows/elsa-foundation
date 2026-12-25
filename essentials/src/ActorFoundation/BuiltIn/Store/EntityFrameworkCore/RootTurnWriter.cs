using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredWait = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Kernel.EntityFramework;

/// <summary>
/// Saves the turn of a running workflow in the open transaction of <paramref name="db"/>: it settles the messages that the turn took,
/// and updates the workflow and its row in the list. The commit has already written the turn's journal, new messages and waits.
/// </summary>
internal sealed class RootTurnWriter(KernelDb db, ActorFoundationDbContext engine, RootTurnCheckpoint turn)
{
    private readonly RootImage _before = turn.Current;
    private readonly string _actor = turn.Current.Actor.Id;
    private readonly int _partition = new InstanceRef(turn.Current.Actor.Id).Partition;
    private readonly bool _ends = turn.Status != InstanceStatus.Running;

    /// <summary>False when the workflow or its messages are no longer what the turn ran on. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(KernelDb db, RootTurnCheckpoint turn, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await new RootTurnWriter(db, engine, turn).TrySaveAsync(token);
    }

    private IQueryable<StoredMessage> Messages => engine.Set<StoredMessage>()
        .Where(row => row.Partition == _partition && row.Target == _actor && row.EventMatch == null);

    private async Task<bool> TrySaveAsync(CancellationToken token)
    {
        if (await HoldActorAsync(token) is not { } actor || !IsWhatTheTurnRanOn(actor)) return false;
        RequireFit();
        if (!(turn.TimedJob ? await SettleJobAsync(token) : await SettleDueInputsAsync(actor, token))) return false;
        if (turn.Recalls is { Length: > 0 }) await RecallAsync(turn.Recalls, token);
        UpdateActor(actor);
        UpdateListItem(actor);
        try { await engine.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException error)
        {
            if (error.Entries.Any(entry => entry.Entity is ActorListItemEntity))
                throw new StoreFormatException("A running workflow is missing from the list.", error);
            return false;
        }

        if (_ends && actor.HasTimers &&
            !await ClearTerminalRootSelfAsync(db, _before.Actor, _partition, _before.Revision, turn.Issue, includeImmediate: false, token))
            return false;
        return turn.ChildEffects is null || await turn.ChildEffects.BindAsync(db, turn.Tenant, token);
    }

    private sealed record HeldActor(long Revision, InstanceStatus Status, bool Retired, bool Suspended, bool Parked, string? Jobs,
        long? NextJobGeneration, string? Parent, string? Children, long ParkGeneration, int StateVersion, string Header, bool HasWaits, bool HasTimers);

    /// <summary>
    /// Holds the workflow's row until the transaction ends. The host that owns the workflow is the only one that writes its waits and
    /// timers, so these can be read without holding them.
    /// </summary>
    private Task<HeldActor?> HoldActorAsync(CancellationToken token)
    {
        string[] settled = [.. turn.Inputs.Select(input => input.InboxKey.Id), .. turn.Recalls ?? []];
        var timers = Messages.Where(row => row.InboxScope == RootSelfScope && row.Kind == RootSelfTimerWire && row.KeptBy == null && !settled.Contains(row.Id));
        return EngineDialect.For(db).Hold<StoredActor>(engine, "\"Id\" = {0}", _actor)
            .Where(row => row.Partition == _partition && row.Tenant == turn.Tenant && row.Reference == turn.Reference)
            .Select(row => new HeldActor(row.Revision, (InstanceStatus)row.Status, row.Retired, row.Suspended, row.ParkAt != null, row.Jobs,
                row.NextJobGeneration, row.Parent, row.Children, row.ParkGeneration, row.StateVersion, row.Header!,
                _ends && engine.Set<StoredWait>().Any(wait => wait.Actor == _actor), _ends && timers.Any()))
            .SingleOrDefaultAsync(token);
    }

    private bool IsWhatTheTurnRanOn(HeldActor actor)
    {
        if (actor.Revision != _before.Revision || actor.Status != InstanceStatus.Running || actor.Retired || actor.Parked ||
            actor.Suspended != _before.Suspended || actor.Jobs != _before.Jobs || actor.NextJobGeneration != _before.NextJobGeneration ||
            actor.HasWaits) return false;
        var header = DurableKeyJson.Read<RootHeader>(actor.Header);
        return header.Model == _before.Model && header.Definition == _before.Definition;
    }

    /// <summary>A running workflow also keeps room for the header that it ends with.</summary>
    private void RequireFit()
    {
        var reserve = _ends ? 0 : Math.Max(0, RootTerminalHeaderBytes(_before.Model, _before.Definition) - System.Text.Encoding.UTF8.GetByteCount(turn.Header));
        if (StableContentBytes(RootState.Prefix, turn.State, turn.Header, turn.Wire, turn.Jobs, reserve, _ends ? 0 : turn.Growth) > RootContentBytes)
            throw new StoreException(Failure.Definite, RootContentFailure);
    }

    /// <summary>A turn for a background job takes its result, or its deadline together with its ticket.</summary>
    private async Task<bool> SettleJobAsync(CancellationToken token)
    {
        // The deadline can only end a job that has no result once it has passed.
        if (turn is { Inputs: [{ Due: { } deadline }, _], JobCompletion: null } && deadline > db.FencedAt) return false;
        var ids = turn.Inputs.Select(input => StoredJobId(input.InboxKey)).ToArray();
        var rows = await Messages.Where(row => row.InboxScope == RootTimedJobScope && ids.Contains(row.Id) && !row.Done)
            .OrderBy(row => row.Seq).ToListAsync(token);
        if (!rows.Select(row => DecodeRootTimedRow(ToKernel(row))).SequenceEqual(turn.Inputs)) return false;
        await engine.Set<ProtectedTimedJobEntity>()
            .Where(row => row.Actor == _actor && row.InboxScope == RootTimedJobScope && ids.Contains(row.Id)).ExecuteDeleteAsync(token);
        rows.ForEach(Settle);
        return true;
    }

    /// <summary>Any other turn takes the first messages that are due, in the order in which they arrived.</summary>
    private async Task<bool> SettleDueInputsAsync(HeldActor actor, CancellationToken token)
    {
        var due = Messages.Where(row => (row.InboxScope == InboxKey.FoundationOccurrenceScope || row.InboxScope == RootSelfScope) && !row.Done);
        var released = due.Where(row => row.ReleasedBy == actor.ParkGeneration);
        due = due.Where(row => row.Due <= db.FencedAt);
        // A workflow that takes no messages still takes an operator's command, and its parent's request to end.
        if (_before.Suspended || turn.WithheldInputs)
            due = due.Where(row => row.Id.StartsWith(OperatorEnvelope.OccurrencePrefix) ||
                row.Kind == Kinds.Terminate && row.Start!.StartsWith(RootChildInputPrefix) && row.Sender == actor.Parent);
        // The messages that the last recovery released go before all others.
        else if (actor.ParkGeneration > 0)
            due = due.Where(row => row.ReleasedBy == actor.ParkGeneration || !released.Any());
        if (turn.Inputs.Any(input => input.InboxKey.Id.StartsWith(ChildCascadePrefix(turn.Reference), StringComparison.Ordinal)))
            due = due.Where(row => row.Start == RootChildCascadeWire);

        var rows = await due.OrderBy(row => row.Seq).Take(turn.Inputs.Length).ToListAsync(token);
        if (!MatchesSettledInputs(db, rows.ConvertAll(ToKernel), turn.Reference, _before.Actor,
                turn.Inputs.Select(input => input.InboxKey).ToArray(), turn.Inputs, turn.Issue)) return false;
        rows.ForEach(Settle);
        return true;
    }

    /// <summary>A message from outside stays, without its content, until a repeated one can no longer arrive.</summary>
    private void Settle(StoredMessage row)
    {
        if (row.KeepUntil is null) engine.Remove(row);
        else (row.Done, row.Payload, row.Start, row.ReplyTo) = (true, null, null, null);
    }

    /// <summary>A recalled message can be gone already.</summary>
    private Task RecallAsync(string[] ids, CancellationToken token) =>
        Messages.Where(row => row.InboxScope == RootSelfScope && ids.Contains(row.Id) && !row.Done).ExecuteDeleteAsync(token);

    private void UpdateActor(HeldActor actor)
    {
        var row = new StoredActor
        {
            Id = _actor, Revision = actor.Revision, Status = (int)actor.Status, Suspended = actor.Suspended, Jobs = actor.Jobs,
            NextJobGeneration = actor.NextJobGeneration, Children = actor.Children, StateVersion = actor.StateVersion, Header = actor.Header
        };
        var entry = engine.Attach(row);
        row.State = RootState.Prefix + turn.State;
        row.StateVersion = turn.StateVersion;
        row.Header = turn.Header;
        row.Status = (int)turn.Status;
        row.Revision = turn.JournalRevision;
        row.WriteRevision = turn.JournalRevision;
        row.Suspended = turn.OperatorSuspension ?? actor.Suspended;
        row.Jobs = turn.Jobs;
        row.NextJobGeneration = turn.JobState is null ? actor.NextJobGeneration : turn.JobState.NextGeneration;
        if (turn.ChildEffects is { } children) row.Children = children.Children;
        if (_ends) (row.TerminalRevision, row.TerminalAt) = (turn.JournalRevision, db.FencedAt);
        // The turn did not read the old state, so EF can't compare it.
        entry.Property(x => x.StateWire).CurrentValue = turn.Wire;
        entry.Property(x => x.StateWire).IsModified = true;
    }

    private void UpdateListItem(HeldActor actor)
    {
        if (!_ends && turn.Header == actor.Header) return;
        var dialect = EngineDialect.For(db);
        var (before, after) = (dialect.ReadListHeader(actor.Header), dialect.ReadListHeader(turn.Header));
        var item = new ActorListItemEntity
        {
            Tenant = turn.Tenant, Reference = turn.Reference, Status = (int)actor.Status, Type = before.Type, Labels = before.Labels,
            DefinitionKey = before.DefinitionKey, CorrelationKey = before.CorrelationKey
        };
        engine.Attach(item);
        (item.Type, item.Labels, item.DefinitionKey, item.CorrelationKey) = (after.Type, after.Labels, after.DefinitionKey, after.CorrelationKey);
        if (_ends)
            (item.Status, item.EndedAt, item.SortAt, item.TerminalRevision) = ((int)turn.Status, db.FencedAt, db.FencedAt, turn.JournalRevision);
    }

    // The decoders still read the rows of KernelDb.
    internal static MessageEntity ToKernel(StoredMessage row) => new()
    {
        Id = row.Id, InboxScope = row.InboxScope, JobGeneration = row.JobGeneration, EventMatch = row.EventMatch, Seq = row.Seq,
        Partition = row.Partition, Target = row.Target, Kind = row.Kind, Payload = row.Payload, Sender = row.Sender, Start = row.Start,
        Due = row.Due, Seen = row.Seen, Attempts = row.Attempts, Trial = row.Trial, KeepUntil = row.KeepUntil, Done = row.Done, ReplyTo = row.ReplyTo
    };
}
