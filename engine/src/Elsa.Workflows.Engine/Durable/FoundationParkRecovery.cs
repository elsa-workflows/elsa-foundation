using Elsa.Actors.Addressing;
using Elsa.Actors.Storage;

namespace Elsa.Workflows.Engine.Durable;

internal readonly record struct ParkRecoveryCredit(bool GateReady, int Rows, long Bytes)
{
    internal const int LimitBytes = 4 * 1024 * 1024;
    internal bool CanRead => GateReady && Rows < ParkLimits.PageRows && Bytes < LimitBytes;
    internal static bool IsTicket(string kind) => kind is Kinds.Job or Kinds.Meet or Kinds.Publish;

    // The in-memory projection charges the full metadata allowance until providers report stored sizes.
    internal static long StoredBytes(int payloadBytes) => payloadBytes + 24L * 1024;

    internal static bool FitsInlineMailbox(IEnumerable<Message> messages)
    {
        int count = 0;
        long bytes = 0;
        foreach (var message in messages)
        {
            // The private self codec may escape unusual code units. Reserve room above the raw envelope size.
            var body = message.Payload;
            var size = body is null ? 0 : System.Text.Encoding.UTF8.GetByteCount(body);
            bytes += StoredBytes(body is not null && (body.Contains('\0') || DurableKeyJson.HasUnpairedSurrogate(body)) ? 3 * size : size);
            if (++count > ParkLimits.PageRows || count > 1 && bytes > LimitBytes) return false;
        }
        return true;
    }
}

internal sealed partial class InMemoryStore
{
    internal ParkPageCursor? FirstUnheldRecoveryInput(InstanceRow actor, ParkRelease release, Predicate<InboxKey> isHeld)
    {
        lock (_gate)
        {
            ParkPageCursor? first = null;
            foreach (var (key, row) in Messages)
            {
                if (!PendingRecoveryInput(actor, release, row) || isHeld(key)) continue;
                var candidate = new ParkPageCursor(row.Seq, key);
                if (first is null || candidate.CompareTo(first.Value) < 0) first = candidate;
            }
            return first;
        }
    }

    private static bool PendingRecoveryInput(InstanceRow actor, ParkRelease release, MessageRow row) =>
        !row.Done && row.ReleasedBy == release && row.Message.Target.Id == actor.Id &&
        row.Message.TargetCreation == actor.Creation && !ParkRecoveryCredit.IsTicket(row.Message.Kind);

    internal ParkRecoveryCredit FoundationRecoveryCredit(InstanceRow actor, Func<InboxKey, bool> handedOffHere)
    {
        lock (_gate)
        {
            var gate = actor.ParkRecovery!.Gate;
            var ready = gate is not { } key || Messages.GetValueOrDefault(key) is not { Done: false } pending ||
                ParkRecoveryCredit.IsTicket(pending.Message.Kind) || handedOffHere(key);
            var release = new ParkRelease(actor.Creation, actor.ParkResolutionGeneration);
            var rows = 0;
            var bytes = 0L;
            foreach (var (id, row) in Messages)
            {
                if (!PendingRecoveryInput(actor, release, row) || handedOffHere(id))
                    continue;
                rows++;
                bytes += ParkRecoveryCredit.StoredBytes(row.PayloadLength);
                if (rows >= ParkLimits.PageRows || bytes >= ParkRecoveryCredit.LimitBytes) break;
            }
            return new(ready, rows, bytes);
        }
    }

    private void ValidateRecoveryOpen(TurnCommit turn, InstanceRow? previous,
        IReadOnlyDictionary<int, long> epochs, long now)
    {
        if (previous is not { Status: InstanceStatus.Faulted, Retired: false, ParkDiscard: null, ParkDiscarded: false } ||
            turn.Row is not { ParkRecovery: { Cursor: null, Restored: 0, Cleared: 0, Gate: null } recovery } next ||
            next != (previous with
            {
                Revision = checked(previous.Revision + 1), Status = InstanceStatus.Running, Fault = null,
                ParkResolutionGeneration = checked(previous.ParkResolutionGeneration + 1), ParkRecovery = recovery, ParkCohort = null,
                ParkTimerDispositions = next.ParkTimerDispositions, ParkRestartedJobs = next.ParkRestartedJobs,
                Jobs = next.Jobs, NextJobGeneration = next.NextJobGeneration
            }) || StoreBatchRules.AddressPartition(previous.Id) is not { } partition || !epochs.ContainsKey(partition) ||
            turn.OpensPark || turn.Delete || turn.FoundationParkClear is not null ||
            turn.FoundationKept is not null || turn.Header is not null ||
            turn.Held is { Count: > 0 } || turn.FoundationHeldPromotions is { Count: > 0 } ||
            turn.FoundationReleasedHolds is { Count: > 0 } ||
            turn.Unsubscribed.Count != 0 || turn.Unsubscribe ||
            turn.Done is not [var request] || turn.Sent is not [var control] ||
            control.Due is not null || control.KeepUntil is not null ||
            Messages.GetValueOrDefault(request) is not { Done: false, Message: { Kind: "engine.recover" } input } ||
            input.Target.Id != next.Id || input.TargetCreation != next.Creation || input.Due > now ||
            input.Operator is not { Selection: { } selection, RecoverMode: { } mode } command ||
            mode != recovery.Mode || input.Id != recovery.Operation)
            throw InvalidDrain();

        var address = new CreationAddress(next.Id, next.Creation);
        if (!_foundationParks.TryGetValue(address, out var park) ||
            !_referenceBirths.TryGetValue(address, out var binding) ||
            !MatchesFoundationSelection(binding.Tenant, binding.Reference, selection))
            throw InvalidDrain();
        var expiry = _foundationParkExpiries.GetValueOrDefault(address);
        if (recovery.Serial != checked((expiry?.Serial ?? 0) + 1) ||
            !ParkDrainEnvelope.For(next, park).MatchesIssued(control, next, recovery.Serial, recovery.Control))
            throw InvalidDrain();
        var timers = turn.FoundationRecoveryTimers;
        if (timers is null || timers.Dispositions != next.ParkTimerDispositions ||
            (mode == ParkRecoveryMode.Retry) != (turn.FoundationRetry is not null))
            throw InvalidDrain();
        ParkRetryOpen? retry = null;
        if (turn.FoundationRetry is { } staged)
        {
            retry = PlanFoundationRetry(previous, binding.Tenant, binding.Reference, park, command.RecoverHandles, timers.Recipes);
            if (retry is null || !retry.Marked.SequenceEqual(staged.Marked) || !retry.TimerRearms.SequenceEqual(staged.TimerRearms) ||
                !retry.AlreadyRearmed.SequenceEqual(staged.AlreadyRearmed))
                throw new StoreException(Failure.Unknown, "The Park's retry selection changed before recovery opened.");
        }
        if (recovery.AlreadyRearmed != (retry?.AlreadyRearmed.Count ?? 0)) throw InvalidDrain();
        var checkedTimers = PlanFoundationTimers(previous, mode, timers.Recipes, retry);
        if (checkedTimers is null || checkedTimers.Dispositions != timers.Dispositions || !checkedTimers.Rearms.SequenceEqual(timers.Rearms) ||
            !checkedTimers.Preserved.SequenceEqual(timers.Preserved))
            throw new StoreException(Failure.Unknown, "The Park's timer rows changed before recovery opened.");
        var jobs = turn.FoundationRecoveryJobs;
        var subscriptionRecipes = turn.FoundationRecoverySubscriptions ?? [];
        if (jobs is null || jobs.Registry != next.Jobs || jobs.NextGeneration != next.NextJobGeneration || jobs.Restarts != next.ParkRestartedJobs ||
            (long)timers.Recipes.Count + jobs.Recipes.Count + subscriptionRecipes.Count > ParkLimits.MaxRestoreWaits)
            throw InvalidDrain();
        var checkedJobs = PlanFoundationJobs(previous, mode, jobs.Recipes, checkedTimers.Bytes, retry);
        if (checkedJobs is null || checkedJobs.Registry != jobs.Registry || checkedJobs.NextGeneration != jobs.NextGeneration ||
            checkedJobs.Restarts != jobs.Restarts || !checkedJobs.Pending.SequenceEqual(jobs.Pending) ||
            !checkedJobs.Retained.SequenceEqual(jobs.Retained) || !checkedJobs.RecalledDeadlines.SequenceEqual(jobs.RecalledDeadlines) ||
            !checkedJobs.DeadlineRearms.Select(WithoutAuthority).SequenceEqual(jobs.DeadlineRearms.Select(WithoutAuthority)) ||
            !checkedJobs.Writes.Select(message => message.WithoutTicketAuthority()).SequenceEqual(jobs.Writes.Select(message => message.WithoutTicketAuthority())))
            throw new StoreException(Failure.Unknown, "The Park's job rows changed before recovery opened.");
        var subscriptions = PlanFoundationSubscriptions(previous, binding.Tenant, subscriptionRecipes, checkedJobs.Bytes);
        if (subscriptions is null || !subscriptions.SequenceEqual(turn.Subscribed) || subscriptions.Any(row => RegisteredSubscription(row) is not null))
            throw InvalidDrain();
        var recalls = expiry?.Armed is { } armed ? jobs.RecalledDeadlines.Append(armed) : jobs.RecalledDeadlines;
        if (!turn.Consumed.SequenceEqual(recalls)) throw InvalidDrain();
        foreach (var message in jobs.Writes)
            if (!message.HasIssuedTicket || Messages.ContainsKey(message.InboxKey)) throw InvalidDrain();
        if (jobs.DeadlineRearms.Any(rearm => !rearm.Envelope.HasIssuedTicket)) throw InvalidDrain();

        static ParkTimerRearm WithoutAuthority(ParkTimerRearm row) => row with { Envelope = row.Envelope.WithoutTicketAuthority() };
    }

    private void ValidateRecoveryInterruption(TurnCommit turn, InstanceRow previous, IReadOnlyDictionary<int, long> epochs)
    {
        var drain = previous.ParkRecovery!;
        var next = turn.Row!;
        var address = new CreationAddress(previous.Id, previous.Creation);
        if (previous.Status != InstanceStatus.Running || next != (previous with
            {
                Revision = checked(previous.Revision + 1), Status = InstanceStatus.Faulted, Fault = next.Fault,
                ParkRecovery = null, ParkCohort = null
            }) || StoreBatchRules.AddressPartition(previous.Id) is not { } partition || !epochs.ContainsKey(partition) ||
            !_foundationParks.TryGetValue(address, out var park) ||
            turn.OpensPark || turn.Delete || !turn.Unsubscribe || turn.FoundationParkClear is not null ||
            turn.FoundationRecoveryPage is not null || turn.Header is not null ||
            turn.FoundationKept!.Values.Any(reason => reason != ParkKeepReason.Consumed) ||
            turn.Consumed is not [var control] || control != drain.Control)
            throw InvalidDrain();

        var expiry = _foundationParkExpiries.GetValueOrDefault(address);
        if (expiry is null)
        {
            if (turn.Sent.Count != 0) throw InvalidDrain();
            return;
        }
        if (expiry.Armed is not null || turn.Sent is not [var replacement] || !replacement.HasIssuedTicket ||
            replacement.Due != expiry.At || replacement.KeepUntil is not null ||
            !ParkDrainEnvelope.For(next, park).MatchesExpiry(replacement, next,
                expiry with { Serial = checked(drain.Serial + 1), Armed = replacement.InboxKey }))
            throw InvalidDrain();
    }

    private void ValidateRecoveryDeleteTakeover(TurnCommit turn, InstanceRow? previous, InstanceRow next,
        ParkRecoveryDeletion deletion, IReadOnlyDictionary<int, long> epochs, long now)
    {
        if (previous is not { Status: not InstanceStatus.Running, Retired: false, ParkRecovery: { Deletion: null } before } ||
            turn.Delete || turn.OpensPark || turn.Journal is not null || turn.FoundationParkClear is not null ||
            turn.FoundationKept is not null || turn.Header is not null ||
            turn.Held is { Count: > 0 } || turn.FoundationReleasedHolds is { Count: > 0 } ||
            turn.Unsubscribe || turn.Subscribed.Count != 0 || turn.Unsubscribed.Count != 0 ||
            StoreBatchRules.AddressPartition(next.Id) is not { } partition || !epochs.ContainsKey(partition) ||
            turn.Consumed.Concat(turn.Done).ToArray() is not [var key] ||
            Messages.GetValueOrDefault(key) is not { Done: false, Message: { Operator: { } command } input } ||
            input.Target.Id != next.Id || input.TargetCreation != next.Creation || input.Due > now ||
            input.Id != deletion.Operation || command.Selection != deletion.Selection)
            throw InvalidDrain();

        var expected = previous with { Revision = checked(previous.Revision + 1), ParkRecovery = before with { Deletion = deletion } };
        if (deletion.ThenDelete)
        {
            if (!AuthorizesEndedRecoverThenDelete(previous, input))
                throw InvalidDrain();
            if (previous.Cascade is null && CascadeRegistry.From(previous).Count != 0)
            {
                if (turn.FoundationCascade is null || turn.Sent.Any(message => !message.CascadeOrigin && message.Kind != Kinds.Cascade))
                    throw InvalidDrain();
                expected = expected with { Jobs = null, Children = null, Cascade = next.Cascade };
            }
            else if (turn.FoundationCascade is not null || turn.Sent.Count != 0) throw InvalidDrain();
        }
        else if (input.Kind != Kinds.Delete || turn.FoundationCascade is not null || turn.Sent.Count != 0 ||
            !_referenceBirths.TryGetValue(new(next.Id, next.Creation), out var binding) ||
            !MatchesFoundationSelection(binding.Tenant, binding.Reference, deletion.Selection, requireTerminal: true))
            throw InvalidDrain();

        if (next != expected) throw InvalidDrain();
    }

    internal static string RecoveryCompleteJournal(ParkRecoveryDrain drain, bool retiring)
    {
        if (drain.Deletion is { } deletion)
            return Json.Write(new
            {
                Outcome = retiring ? "deleted" : "protected", deletion.Operation,
                Drain = new { Outcome = "recovered", drain.Operation, drain.Restored, drain.Cleared, drain.AlreadyRearmed }
            });
        return Json.Write(new { Outcome = "recovered", drain.Operation, drain.Restored, drain.Cleared, drain.AlreadyRearmed });
    }

    private void ValidateRecoveryStep(TurnCommit turn, InstanceRow? previous, IReadOnlyDictionary<int, long> epochs, long now)
    {
        var page = turn.FoundationRecoveryPage;
        var retiring = turn.Delete && previous is { Status: not InstanceStatus.Running, ParkRecovery.Deletion: not null };
        if (previous is not { ParkRecovery: { } before, ParkDiscard: null, Retired: false } ||
            turn.Row is not { } next || next.Revision != checked(previous.Revision + 1) ||
            StoreBatchRules.AddressPartition(previous.Id) is not { } partition || !epochs.ContainsKey(partition) ||
            turn.OpensPark || turn.Delete && !retiring || turn.FoundationParkClear is not null ||
            turn.Consumed is not [var key] || key != before.Control || turn.Done.Count != 0 ||
            turn.Held is { Count: > 0 } || turn.FoundationReleasedHolds is { Count: > 0 } ||
            turn.Subscribed.Count != 0 || turn.Unsubscribed.Count != 0 || turn.Unsubscribe != retiring ||
            turn.Header is not null || turn.FoundationKept is not null ||
            turn.FoundationHeldPromotions is { Count: > 0 } ||
            Messages.GetValueOrDefault(key) is not { Done: false } input || input.Message.Due > now)
            throw InvalidDrain();

        var address = new CreationAddress(previous.Id, previous.Creation);
        var release = new ParkRelease(address.Creation, previous.ParkResolutionGeneration);
        if (!_foundationParks.TryGetValue(address, out var park) || _foundationParkExpiries.GetValueOrDefault(address)?.Armed is not null)
            throw InvalidDrain();
        var envelope = ParkDrainEnvelope.For(previous, park);
        if (!envelope.Matches(input.Message, previous, before.Control)) throw InvalidDrain();
        var running = previous.Status == InstanceStatus.Running;
        var suspended = running && previous.Suspended;

        if (next.ParkRecovery is not { } after)
        {
            ParkRelease? remaining = running && FirstUnheldRecoveryInput(previous, release, _ => false) is not null ? release : null;
            if (page is not null || turn.Sent.Count != 0 || suspended ||
                (retiring ? !next.Retired : next != (previous with
                {
                    Revision = next.Revision, ParkRecovery = null, ParkTimerDispositions = null, ParkRestartedJobs = null, ParkCohort = remaining, EndedDuringParkRecovery = !running
                })) ||
                turn.Journal != RecoveryCompleteJournal(before, retiring) ||
                ReadFoundationRecoveryPage(address, park, release.Generation, after: before.Cursor, limit: 1) is not { Count: 0 } ||
                !running && ReadEndedFoundationRecoveryPage(address, park, release.Generation, limit: 1) is not { Count: 0 })
                throw InvalidDrain();
            return;
        }

        if (next != (previous with { Revision = next.Revision, ParkRecovery = after, Jobs = JobsAfterRecoveryPage(previous, page) }) ||
            turn.Sent is not [var control] || control.KeepUntil is not null ||
            after.Serial != checked(before.Serial + 1) || !envelope.MatchesIssued(control, next, after.Serial, after.Control))
            throw InvalidDrain();
        var rescheduled = before with { Serial = after.Serial, Control = control.InboxKey };
        if (page is null)
        {
            if (control.Due is null || after != rescheduled) throw InvalidDrain();
            return;
        }
        if (suspended || page.Park != park || control.Due is not null) throw InvalidDrain();

        var current = page.TerminalInputs
            ? ReadEndedFoundationRecoveryPage(address, park, release.Generation, page.Rows.Count)
            : ReadFoundationRecoveryPage(address, park, release.Generation, before.Cursor, page.Rows.Count);
        if (current is null) throw InvalidDrain();
        if (!current.SequenceEqual(page.Rows))
            throw new StoreException(Failure.Unknown, "The Park recovery inputs changed before the page committed.");

        if (page.TerminalInputs)
        {
            if (after != (rescheduled with { Gate = null }))
                throw InvalidDrain();
            return;
        }
        var restored = current.Where(row => before.Restores(row, previous.Status)).ToArray();
        var paired = current.Count(row => row.PairedJobInput is not null);
        var gate = restored.LastOrDefault()?.Cursor.Key;
        if (after != (rescheduled with
            {
                Cursor = current[^1].Cursor,
                Restored = checked(before.Restored + restored.Length + (running ? paired : 0)),
                Cleared = checked(before.Cleared + current.Count - restored.Length + (running ? 0 : paired)), Gate = gate
            }))
            throw InvalidDrain();
    }
}
