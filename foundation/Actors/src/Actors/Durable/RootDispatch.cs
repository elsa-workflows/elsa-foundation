using Contract = Elsa.Actors.Core;
using Durable = Elsa.Actors.Durable;

namespace Elsa.Actors.Durable;

/// <summary>Qualified read results supplied by the store for a generated root. Reads belong to the
/// same admitted creation or loaded revision as the envelope or checkpoint passed here.</summary>
internal interface IRootDispatchHeaders
{
    (string Tenant, string Reference) Creator(Elsa.Actors.Durable.Message creator);
    Elsa.Actors.Durable.FoundationDispatchHeader Checkpoint(Elsa.Actors.Durable.InstanceRow row);
    Func<Elsa.Actors.Durable.StartSpec, object, bool>? ValidateInlineMaterial => null;
    object? InlineIssuer => null;
    bool SupportsInlineStarts => ValidateInlineMaterial is not null;
    bool AllowsWriteFreeInlineCompletion(string tenant) => true;
    bool SupportsChildren => false;
    Func<string, string>? ChildMessageHandle => null;
    string? ChildReference(string tenant, Elsa.Actors.Addressing.CreationAddress address) => null;
}

internal sealed partial class ActorAdapter
{
    private Contract.ActorHeader RootStartHeader(Elsa.Actors.Durable.TurnInput input)
    {
        var spec = input.Spec!;
        var (tenant, reference) = roots!.Creator(input.Taken[input.From].Message);
        return new(new(reference), spec.Model, tenant, Contract.ActorStatus.Running, null,
            RootParent(tenant, spec.Parent, spec.ParentCreation), null, spec.Definition, StartLabels.Decode(spec.Labels));
    }

    private Contract.ActorHeader RootHeader(Elsa.Actors.Durable.InstanceRow row)
    {
        var metadata = row.FoundationDispatchHeader ?? roots!.Checkpoint(row);
        return new(new(metadata.Reference), row.Model, metadata.Tenant, (Contract.ActorStatus)row.Status, row.Fault,
            RootParent(metadata.Tenant, row.Parent, row.ParentCreation), metadata.Terminal?.At, metadata.Header.TypeData, metadata.Header.Labels);
    }

    private Contract.ActorRef? RootParent(string tenant, string? parent, long creation) =>
        parent is not null && roots!.ChildReference(tenant, new(parent, creation)) is { } reference ? new(reference) : null;

    private static bool IsRootControl(Elsa.Actors.Durable.Message message) => message is
    {
        Kind: Elsa.Actors.Durable.Kinds.Suspend or Elsa.Actors.Durable.Kinds.Resume or Elsa.Actors.Durable.Kinds.Terminate or Elsa.Actors.Durable.Kinds.Delete,
        InboxScope: Elsa.Actors.Storage.InboxKey.OccurrenceScope, StorageId: not null, TargetCreation: 1, KeepUntil: not null,
        Operator: { Selection: null, RecoverMode: null, RecoverHandles: null },
        Start: null, Payload: null, EventMatch: null, Sender: null, SenderCreation: 0, ActorAuthored: false, JobGeneration: 0
    } && (message.Kind == Elsa.Actors.Durable.Kinds.Delete
            // S5b-3b: a Delete names the root's terminal mark, or the Park of a parked root.
            ? (message.Operator.QualifiedTerminal is not null) != (message.Operator.RootParkMark is not null)
            : message.Operator.QualifiedTerminal is null)
        && (message.ReplyTo is not null) == message.Operator.RootHeldReply
        && (message.ReplyTo is null || message.Kind is Elsa.Actors.Durable.Kinds.Terminate or Elsa.Actors.Durable.Kinds.Delete &&
            Elsa.Actors.Durable.ReplyTo.Parse(message.ReplyTo) is { BeforeCommit: false })
        && (message.Operator.RootThenDelete ? message.Kind == Elsa.Actors.Durable.Kinds.Terminate && message.Operator.DeleteTarget is not null
            : message.Operator.DeleteTarget is null);

    private bool IsRootRecover(Elsa.Actors.Durable.Message message) => roots is not null && message is
    {
        Kind: Contract.Kinds.Recover, InboxScope: Elsa.Actors.Storage.InboxKey.OccurrenceScope, StorageId: not null, TargetCreation: 1,
        KeepUntil: not null, ReplyTo: null, Start: null, Payload: null, EventMatch: null, Sender: null, SenderCreation: 0,
        ActorAuthored: false, JobGeneration: 0,
        Operator: { Selection: null, RecoverMode: Elsa.Actors.Durable.ParkRecoveryMode.Resume or Elsa.Actors.Durable.ParkRecoveryMode.Retry, RecoverHandles: null, QualifiedTerminal: null,
            DeleteTarget: null, RootThenDelete: false, RootHeldReply: false, RootParkMark: not null, RootParkWindow: >= 0, RootParkFacts: not null }
    };

    // One page of a qualified root's kept set resolves in one fenced commit: the store restores the arrivals and clears the
    // fault input. Any other case keeps the Park, consumes the command and journals a refusal at the next revision.
    internal TurnOutcome RecoverRootPark(InstanceRow row, Delivery recover)
    {
        var message = recover.Message;
        var command = message.Operator!;
        var facts = command.RootParkFacts!;
        var retriesFailed = facts.RestoresFailedDelivery(command);
        var rearms = new List<ParkTimerRecipe>();
        var subscriptions = new List<SubscriptionRow>();
        OperatorRefusal? refusal = message.Target.Id != row.Id || row.Creation != 1 ? OperatorRefusal.Target
            : row is not { Status: InstanceStatus.Faulted, Retired: false, Suspended: false } || facts.Mark != command.RootParkMark ? OperatorRefusal.Selection
            : facts.Clearing is not null ? OperatorRefusal.Clearing
            : command.RecoverMode == ParkRecoveryMode.Retry && !retriesFailed ? OperatorRefusal.FailedDelivery
            : !facts.Page.Fits ? OperatorRefusal.Page
            : !(facts.FailedAtStart ? retriesFailed : CanRecoverRootWaits(row, facts, rearms, subscriptions)) ? OperatorRefusal.Plan : null;
        if (refusal is { } reason) return RefuseCommand(row, recover, reason);

        var revision = checked(row.Revision + 1);
        return new(row.Id)
        {
            Expected = row.Revision, Revision = revision, Status = InstanceStatus.Running, Consumed = [recover],
            Row = row with { Status = InstanceStatus.Running, Fault = null, Jobs = facts.RemainingJobs, Revision = revision },
            Command = new RecoverParkedActor(message, facts.Revision)
            {
                Jobs = facts.RemainingJobs, Rearms = rearms,
                Retried = retriesFailed ? facts.FailedInput : null, Skipped = retriesFailed ? null : facts.FailedInput
            },
            Subscribed = subscriptions,
            Journal = Json.Write(new { Outcome = "recovered", Operation = message.Id, Restored = facts.Page.Rows + (retriesFailed ? 1 : 0), Cleared = facts.Consumed - (retriesFailed ? 1 : 0), AlreadyRearmed = 0 })
        };
    }

    // The command is settled at the next revision, and the history says why it was refused. Nothing else of the actor changes.
    internal TurnOutcome RefuseCommand(InstanceRow row, Delivery command, OperatorRefusal reason)
    {
        var revision = checked(row.Revision + 1);
        var refused = new TurnOutcome(row.Id)
        {
            Expected = row.Revision, Row = row with { Revision = revision }, Revision = revision, Status = row.Status, Consumed = [command],
            Journal = reason.Entry(command.Message.Id),
            Command = new RefuseOperatorCommand(command.Message, row.Revision)
            {
                CommandsOnly = TakesOnlyCommands(row)
            }
        };
        refused.ReplyTo(command, new CreationResult(row.Id, reason switch
        {
            OperatorRefusal.Selection => "StaleSelection", OperatorRefusal.Outstanding => "WorkOutstanding", OperatorRefusal.Clearing => "ResolutionOpen",
            OperatorRefusal.Protected => "Protected", OperatorRefusal.Unavailable => "ProtectionUnavailable", _ => "Parked"
        }, command.Message.TargetCreation, row.Creation), creationRefusal: true);
        return refused;
    }

    private bool TakesOnlyCommands(InstanceRow row) =>
        row.Status == InstanceStatus.Running && (row.Suspended || RootActor(row.Model)?.Withholds(RootHeader(row)) == true);

    private TurnOutcome? CommandOnParkedRoot(TurnInput input) =>
        roots is not null && input.Row is { Status: InstanceStatus.Faulted, Retired: false, Creation: 1, FoundationDispatchHeader.Terminal: null } row &&
        input.Taken is [{ Durable: true, Message: var control } command] && control.Target.Id == row.Id &&
        (IsRootControl(control) || roots.SupportsChildren && control is { Kind: Kinds.Terminate, Operator.RootParkMark: not null } && MatchesRootChildInput(row, control))
            ? DecideOnParkedRoot(row, command, input.Services.Now) : null;

    // What an operator's command does to a failed workflow. A Terminate or Delete that names its park ends the workflow when one commit can
    // clear everything that the workflow keeps. Otherwise it clears the first page and answers "started", and each reminder to itself clears
    // the next one. Any other command is refused, and the workflow stays as it is.
    internal TurnOutcome DecideOnParkedRoot(InstanceRow row, Delivery command, long now)
    {
        var control = command.Message;
        var revision = checked(row.Revision + 1);
        var (mark, facts, clear) = (control.Operator!.RootParkMark, control.Operator.RootParkFacts, control.Operator.RootParkClear);
        var deletes = control.Kind == Kinds.Delete || control.Operator.RootThenDelete;
        OperatorRefusal? reason = control.Kind is not (Kinds.Terminate or Kinds.Delete) || mark is null || facts is null ? OperatorRefusal.Parked
            : clear ? facts.Clearing != control.Id || facts.Mark != mark ? OperatorRefusal.Selection : null
            : facts.Clearing is not null ? OperatorRefusal.Clearing : facts.Mark != mark ? OperatorRefusal.Selection
            : facts.Outstanding || deletes && (facts.Residue || roots.SupportsChildren && row.Parent is not null) ? OperatorRefusal.Outstanding : null;
        // S5b-3b: a Delete runs ProtectsDeletion at its Open, as the in-memory OpenParkDelete does. A protected root, or one
        // whose protection cannot be read, is refused with its Park and kept rows as they are. A single page is its own Open.
        if (reason is null && !clear && control.Kind == Kinds.Delete)
            reason = DeletionRefusal(RootHeader(row), row.State, now) switch
            {
                null => null, "Protected" => OperatorRefusal.Protected, _ => OperatorRefusal.Unavailable
            };
        if (reason is null && !facts!.Page.Fits)
        {
            var page = new TurnOutcome(row.Id)
            {
                Expected = row.Revision, Row = row with { Revision = revision }, Revision = revision, Status = row.Status, Consumed = [command],
                Journal = clear ? null : Json.Write(new { Outcome = "clearing", Operation = control.Id, Cleared = facts.Page.Rows }),
                Command = new EndParkedActor(control, facts.Revision) { Page = facts.Page.Rows }
            };
            page.ReplyTo(command, "started");
            return page;
        }
        if (reason is null)
        {
            var cleared = facts!.Cleared + facts.Page.Rows;
            if (control.Kind == Kinds.Delete) return DeleteParkedRoot(row, command, cleared, clear, now);
            var ended = row with
            {
                Status = InstanceStatus.Cancelled, Suspended = false, Revision = revision,
                FoundationDispatchHeader = row.FoundationDispatchHeader! with { RefreshTerminal = true }
            };
            // S5b-3a: a Terminate-then-delete retires the ended root in the same commit, unless the row is protected then;
            // a protected row is terminated and kept, as the in-memory drain's Complete does.
            var kept = control.Operator.RootThenDelete && DeletionRefusal(RootHeader(ended), row.State, now) is not null;
            if (control.Operator.RootThenDelete && !kept)
            {
                var marker = CreationProtocol.Retire(row with { Status = InstanceStatus.Cancelled });
                var deleted = new TurnOutcome(row.Id)
                {
                    Row = marker, Expected = row.Revision, Revision = marker.Revision, Status = marker.Status, Consumed = [command],
                    Journal = """["delete"]""", Delete = true, Unsubscribe = true, Command = new DeleteActor(control, facts.Revision)
                };
                deleted.ReplyTo(command, "deleted");
                return deleted;
            }
            var terminated = new TurnOutcome(row.Id)
            {
                Expected = row.Revision, Row = ended, Revision = revision, Status = ended.Status, Consumed = [command], Unsubscribe = true,
                Journal = kept ? Json.Write(new { Outcome = "protected", Disposition = "terminated", Operation = control.Id, Cleared = cleared })
                    : Json.Write(new { Outcome = "terminated", Operation = control.Id, Cleared = cleared }),
                Command = new EndParkedActor(control, facts.Revision)
            };
            if (roots.SupportsChildren && ended.Parent is not null)
            {
                if (row.Children is not null || row.Jobs is not null)
                    CascadeProtocol.Open(terminated, CascadeRegistry.From(row));
                terminated.Sent.Add(FoundationChildNotice.Create(ended, null, final: true));
                RequireRootOutcome(terminated, row, control);
                terminated.ClearsPrivateTimersOnEnd = issueSelf is not null;
            }
            terminated.ReplyTo(command, kept ? "terminated and kept" : "terminated");
            return terminated;
        }
        return RefuseCommand(row, command, reason.Value);
    }

    // S5b-3b: a Delete of a parked root has no end of its own (observability, "Delete during a drain"). The commit that
    // leaves nothing kept retires the root still Faulted. A single page checked protection at its Open; the last page of a
    // clearing runs ProtectsDeletion once more, as the in-memory Complete does. Protection that appeared during the clearing
    // resolves the Park as a discard would (DT-4, the end state only): Faulted under a new terminal mark, journalled as
    // protected. An answer that cannot be read neither deletes nor discards: the control is refused as "unavailable", the
    // clearing stays open, and the store inserts the next control, due after a delay that doubles.
    private TurnOutcome DeleteParkedRoot(InstanceRow row, Delivery command, long cleared, bool completes, long now)
    {
        var protection = completes ? DeletionRefusal(RootHeader(row), row.State, now) : null;
        if (protection is null)
        {
            var marker = CreationProtocol.Retire(row);
            var deleted = new TurnOutcome(row.Id)
            {
                Row = marker, Expected = row.Revision, Revision = marker.Revision, Status = marker.Status, Consumed = [command],
                Journal = """["delete"]""", Delete = true, Unsubscribe = true,
                Command = new DeleteActor(command.Message, command.Message.Operator!.RootParkFacts!.Revision)
            };
            deleted.ReplyTo(command, "deleted");
            return deleted;
        }
        if (protection != "Protected") return RefuseUnreadableProtection(row, command);
        var revision = checked(row.Revision + 1);
        return new TurnOutcome(row.Id)
        {
            Expected = row.Revision, Revision = revision, Status = row.Status, Consumed = [command], Unsubscribe = true,
            Row = row with { Revision = revision, FoundationDispatchHeader = row.FoundationDispatchHeader! with { RefreshTerminal = true } },
            Journal = Json.Write(new { Outcome = "protected", Disposition = "discarded", Operation = command.Message.Id, Cleared = cleared }),
            Command = new EndParkedActor(command.Message, command.Message.Operator!.RootParkFacts!.Revision) { StaysFailed = true }
        };
    }

    // The clearing stays open and the store sends its last page again, until that has failed too often.
    internal TurnOutcome RefuseUnreadableProtection(InstanceRow row, Delivery command)
    {
        var facts = command.Message.Operator!.RootParkFacts!;
        var stops = facts.StopsForUnreadableProtection;
        var refused = RefuseCommand(row, command, OperatorRefusal.Unavailable);
        if (stops) refused.Journal = FoundationRootParkFacts.ProtectionStopped(command.Message.Id, facts.Cleared);
        refused.Command = new RefuseOperatorCommand(command.Message, facts.Revision)
        {
            StopsClearing = stops, RetryDelay = stops ? null : facts.ProtectionRetryDelay
        };
        return refused;
    }

    // An ended root settles a command which names its old Park without a journal entry. A recovered root must
    // also refuse the old selection, but its running checkpoint records the outcome before releasing the caller.
    private Elsa.Actors.Durable.TurnOutcome? RefuseStaleParkCommand(Elsa.Actors.Durable.TurnInput input)
    {
        if (roots is null ||
            input.Row is not { Retired: false, Creation: 1, FoundationDispatchHeader: { } header } row ||
            input.Taken is not [{ Durable: true, Message: { Operator.RootParkMark: not null } control } command] ||
            !IsRootControl(control) || control.Target.Id != row.Id) return null;
        if (row.Status != Elsa.Actors.Durable.InstanceStatus.Running)
            return header.Terminal is not null ? Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, row, input.Taken, "StaleSelection") : null;
        if (header.Terminal is not null ||
            control is not { Kind: Elsa.Actors.Durable.Kinds.Terminate or Elsa.Actors.Durable.Kinds.Delete, Operator.RootParkClear: false }) return null;
        return RefuseCommand(row, command, OperatorRefusal.Selection);
    }

    private bool CanRecoverRootWaits(Elsa.Actors.Durable.InstanceRow row, Elsa.Actors.Durable.FoundationRootParkFacts facts,
        List<Elsa.Actors.Durable.ParkTimerRecipe> rearms, List<Elsa.Actors.Durable.SubscriptionRow> subscriptions)
    {
        try
        {
            var header = RootHeader(row);
            if (RootActor(row.Model) is not { } handler) return false;
            var plan = handler.RestoreWaits(header, row.State);
            if (!CanRecoverTimers(row, facts, plan.Timers, plan.Jobs.Count, rearms, out var timerBytes))
                return false;
            var subscriptionBytes = 0L;
            if (plan.Subscriptions.Count != 0)
            {
                if (roots is null ||
                    plan.Subscriptions.Count > ParkLimits.MaxRestoreWaits - plan.Timers.Count - plan.Jobs.Count)
                    return false;
                var keeping = plan.Subscriptions.Count(subscription => subscription.Keep);
                subscriptionBytes = Elsa.Actors.Durable.InMemoryStore.SubscriptionRestoreBytes(plan.Subscriptions.Count, keeping);
                if (timerBytes + subscriptionBytes > ParkLimits.MaxRestoreBytes)
                    return false;
                var distinct = new HashSet<(string Key, string Wait)>();
                foreach (var subscription in plan.Subscriptions)
                {
                    if (subscription.Key is null || subscription.Wait is null ||
                        !Elsa.Actors.Durable.FoundationMetadataLimits.FitsLiveWaitName(subscription.Key) || !Elsa.Actors.Durable.FoundationMetadataLimits.FitsLiveWaitName(subscription.Wait) ||
                        !distinct.Add((subscription.Key, subscription.Wait))) return false;
                    subscriptions.Add(new(header.Tenant + "_" + subscription.Key, row.Id, subscription.Wait, Creation: row.Creation)
                        { Tenant = header.Tenant, FoundationKeepsEvents = subscription.Keep });
                }
            }
            var registered = Elsa.Actors.Durable.JobRegistry.Read(row.Jobs);
            if (registered.Count == 0) return plan.Jobs.Count == 0;
            if (roots is not null)
                return plan.Jobs.Count == registered.Count && plan.Jobs.Count <= ParkLimits.MaxRestoreWaits &&
                    Elsa.Actors.Durable.InMemoryStore.FitsRegisteredParkJobRecipes(row, registered,
                        plan.Jobs.Select(job => new Elsa.Actors.Durable.ParkJobRecipe(job.Key, job.Arguments, job.Deadline, job.Pool)),
                        timerBytes + subscriptionBytes);
            return registered is [var job] && plan.Jobs is [var recipe] && job.Key == recipe.Key &&
                job.Generation >= 0 && job.Generation < (row.NextJobGeneration ?? 1) &&
                Elsa.Actors.Durable.InMemoryStore.FitsSingleParkJobRecipe(row, new(recipe.Key, recipe.Arguments, recipe.Deadline, recipe.Pool), timerBytes + subscriptionBytes);
        }
        catch (Exception) { return false; }
    }

    private bool CanRecoverTimers(Elsa.Actors.Durable.InstanceRow row, Elsa.Actors.Durable.FoundationRootParkFacts facts,
        IReadOnlyList<Contract.TimerSpec> timers, int jobs, List<Elsa.Actors.Durable.ParkTimerRecipe> rearms, out long bytes)
    {
        bytes = 0;
        if (timers.Count == 0) return true;
        if (roots is null || issueSelf is not { } issuer || facts.Timers is null ||
            timers.Count > ParkLimits.MaxRestoreWaits - jobs) return false;

        var kept = facts.Timers.ToDictionary(timer => timer.Id, StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var timer in timers)
        {
            if (timer.Id is null || timer.Kind is null || !names.Add(timer.Id)) return false;
            var envelope = Elsa.Actors.Durable.FoundationSelfSend.Create(row.Id, row.Creation, timer.Id, timer.Kind, timer.Payload, timer.Due);
            if (!Elsa.Actors.Durable.FoundationSelfSend.IsSelfInput(envelope, row.Id, row.Creation) ||
                !Elsa.Actors.Durable.FoundationMetadataLimits.FitsComposed(envelope))
                return false;
            var recipe = new Elsa.Actors.Durable.ParkTimerRecipe(timer.Id, timer.Kind, timer.Payload, timer.Due);
            bytes += recipe.RestoreBytes;
            if (kept.TryGetValue(timer.Id, out var pending))
            {
                if (pending != envelope) return false;
            }
            else if (Elsa.Actors.Durable.FoundationSelfSend.HasTimerTag(issuer.Handle, Elsa.Actors.Addressing.CreationAddress.Origin(row.Id, row.Creation), timer.Id)) rearms.Add(recipe);
            else return false;
            if (bytes > ParkLimits.MaxRestoreBytes) return false;
        }
        return true;
    }

    private Elsa.Actors.Durable.TurnOutcome? SettleRootDeletion(Elsa.Actors.Durable.TurnInput input)
    {
        if (input.Taken is not [{ Durable: true, Message: { Operator: { } command } message }] ||
            message.Kind != Elsa.Actors.Durable.Kinds.Delete && !command.RootThenDelete) return null;
        var row = input.Row;
        // One commit can't end children and jobs and delete the workflow too, and a parent still waits for its running child.
        // Such a workflow records the refusal and goes on.
        if (row is { Status: InstanceStatus.Running })
            return command.RootThenDelete && row is { Children: null, Jobs: null, Parent: null }
                ? null : RefuseCommand(row, input.Taken[0], OperatorRefusal.Outstanding);
        if (row is not { Creation: 1, Retired: false, Children: null, Jobs: null, FoundationDispatchHeader: { } header } ||
            row.Parent is not null && roots?.SupportsChildren != true ||
            RootActor(row.Model) is null || row.Id != message.Target.Id || message.TargetCreation != row.Creation || header.Terminal is null ||
            (command.RootThenDelete ? command.DeleteTarget != header.Reference : header.Terminal != command.QualifiedTerminal))
            return Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, row, input.Taken, "StaleSelection");

        var current = RootHeader(row);
        var now = input.Services.Now;
        var externalGuard = RootActor(row.Model) as Contract.IActorTerminalDeletionGuard;
        if (externalGuard is not { HasExternalDeletionGuard: true } && DeletionRefusal(current, row.State, now) is { } protection)
            return Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, row, input.Taken, protection);
        var marker = Elsa.Actors.Durable.CreationProtocol.Retire(row);
        var outcome = new Elsa.Actors.Durable.TurnOutcome(input.Actor)
        {
            Row = marker, Expected = row.Revision, Revision = marker.Revision, Status = marker.Status,
            Consumed = [.. input.Taken], Journal = """["delete"]""", Delete = true, Unsubscribe = true, Command = new DeleteActor(message, row.Revision)
        };
        if (externalGuard is { HasExternalDeletionGuard: true })
            outcome.PrepareCommand = async cancellationToken =>
            {
                string? refusal;
                try
                {
                    refusal = await externalGuard.ProtectsTerminalDeletionAsync(current, row.State, now, cancellationToken)
                        ? "Protected" : null;
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    refusal = "ProtectionUnavailable";
                }

                return refusal is null ? outcome : Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, row, input.Taken, refusal);
            };
        outcome.ReplyTo(input.Taken[0], "deleted");
        return outcome;
    }

    private static bool MatchesRootChildInput(Elsa.Actors.Durable.InstanceRow? row, Elsa.Actors.Durable.Message message) =>
        message.FoundationRootChildInput && row is { Parent: not null } child &&
        message.Target.Id == child.Id && message.TargetCreation == child.Creation &&
        message.Sender == child.Parent && message.SenderCreation == child.ParentCreation;

    private Elsa.Actors.Durable.TurnOutcome RefuseRootInput(Elsa.Actors.Durable.TurnInput input, string reason)
    {
        var refused = Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, input.Row, input.Taken, reason);
        // A creator rejected before its first checkpoint and an auxiliary direct input both need a
        // fenced inbox disposition without running any actor or editing its checkpoint.
        if (auxiliaryActor is not null && input.Taken is [{ Durable: true, Message: var message }] &&
            (input.Row is null && message is { InboxScope: 0, Start: not null, FoundationRootBinding: not null } ||
                RefusesAuxiliaryInput(input.Row, input.Taken[0])))
            refused.Command = new RefuseInput(message);
        return refused;
    }

    private string? RootRefusal(Elsa.Actors.Durable.TurnInput input)
    {
        var auxiliary = IsAuxiliary(input.Row?.Model ?? input.Spec?.Model);
        if (input.Row is { Status: not Elsa.Actors.Durable.InstanceStatus.Running }) return "Ended";
        if (input.Row is { } row && (row.Creation != 1 || row.Retired ||
            row.ParkRecovery is not null || row.ParkCohort is not null || row.ParkDiscard is not null || row.Cascade is not null ||
            rootJobHandle is null && row.Jobs is not null || roots?.SupportsChildren != true && (row.Children is not null || row.Parent is not null)))
            return "RootDispatchUnavailable";

        if (input.Row is not null && input.Taken is [var command] && command.Durable && IsRootControl(command.Message) &&
            command.Message.Target.Id == input.Actor) return null;

        if (rootJobHandle is not null && input.Row is { } bound && input.Taken is [var job] &&
            (Elsa.Actors.Durable.RootJobTicket.IsCompletion(job, bound) ||
                rootTimedJobSettlement && job.Durable && Elsa.Actors.Durable.RootJobTicket.IsRecordedResult(job.Message, bound))) return null;

        foreach (var delivery in input.Taken)
        {
            var message = delivery.Message;
            if (!auxiliary && roots?.SupportsInlineStarts == true && !delivery.Durable && input.Row is null &&
                input.Taken.Count == 1 && message.Start?.FoundationInlineTenant is { } tenant &&
                message.FoundationRootBinding is { } identity && tenant == identity.Tenant && identity.Actor == input.Actor &&
                message.Target.Id == input.Actor && message.InboxKey == new Elsa.Actors.Storage.InboxKey("root:" + input.Actor) &&
                message.Start is { Ephemeral: true, Parent: null, Creation: { Generation: 1, Previous: 0 } } &&
                message is { Kind: Elsa.Actors.Durable.Kinds.Start, TargetCreation: 1, Sender: null, Due: null, KeepUntil: null,
                    Operator: null, ActorAuthored: false, BindFoundationChild: false } &&
                (message.ReplyTo is null || rootHeldReplies && delivery.ReplyTenant == tenant))
                continue;
            if (issueSelf is not null && input.Row is { } issuer &&
                (delivery.Durable || roots?.SupportsInlineStarts == true && issuer.FoundationInlineBirth is not null) &&
                Elsa.Actors.Durable.FoundationSelfSend.IsSelfInput(message, issuer.Id, issuer.Creation)) continue;
            if (!auxiliary && roots?.SupportsChildren == true && message.FoundationRootChildNotice && delivery.Durable)
            {
                if (ChildNoticeError(input.Row, message) is { } error) return error;
                continue;
            }
            if (!auxiliary && roots?.SupportsChildren == true && message.FoundationRootChildInput && delivery.Durable)
            {
                if (!MatchesRootChildInput(input.Row, message)) return "WrongParent";
                continue;
            }
            if (message.FoundationScheduleControl is { } trusted)
            {
                if (!auxiliary || !delivery.Durable || input.Row is not { FoundationDispatchHeader: { } dispatch } controlled ||
                    controlled.Model != trusted.ActorType || dispatch.Tenant != trusted.Tenant ||
                    message.Target.Id != controlled.Id || message.TargetCreation != controlled.Creation)
                    return "RootDispatchUnavailable";
                continue;
            }
            var childStart = !auxiliary && roots?.SupportsChildren == true && message.BindFoundationChild && message.Start is not null;
            if (auxiliary && (message.Start is null || message.BindFoundationChild || message.ReplyTo is not null ||
                message.FoundationRootBinding is null))
                return "RootDispatchUnavailable";
            if (!delivery.Durable || message.Target.Id != input.Actor || message.TargetCreation != 1 ||
                message.Sender is not null && !childStart || message.EventMatch is not null ||
                message.ActorAuthored || message.Operator is not null)
                return "RootDispatchUnavailable";
            // A held caller is answered on a start as on a direct input. On a start this check is structural: the poll takes
            // both the caller's tenant and the root's from the root's birth binding. Isolation holds where the route is
            // made and where it lands: admission writes a route only for a request of the root's own tenant, and
            // Requests.TryReceive refuses a reply whose tenant is not its caller's. After the start, the caller's tenant
            // is checked against the checkpoint's header.
            if (message.ReplyTo is not null && (!rootHeldReplies || delivery.ReplyTenant is not { } callerTenant ||
                (message.Start is not null ? message.FoundationRootBinding?.Tenant : input.Row?.FoundationDispatchHeader?.Tenant) != callerTenant))
                return "RootDispatchUnavailable";
            if (message.Start is not null)
            {
                if (input.Row is not null || message.Start is not { Creation: { Generation: 1, Previous: 0 }, Ephemeral: false } ||
                    message.Start.Parent is not null && !childStart || message.InboxScope != 0 || message.Kind != Elsa.Actors.Durable.Kinds.Start || message.StorageId != "root:" + input.Actor)
                    return "RootDispatchUnavailable";
            }
            else if (message.InboxScope != Elsa.Actors.Storage.InboxKey.OccurrenceScope || message.StorageId is null ||
                message.Kind.StartsWith("engine.", StringComparison.Ordinal))
                return "RootDispatchUnavailable";
        }
        return null;
    }

    private bool HasPublicEventReplyRoute(Elsa.Actors.Durable.Delivery delivery) =>
        roots is not null && rootHeldReplies && delivery.Durable &&
        delivery.ReplyRoute is { Tenant: not null } route &&
        Elsa.Actors.Durable.ReplyTo.Parse(route.Address) is { Node.Length: > 0, Request: var registration, Deadline: > 0 } &&
        Elsa.Actors.Durable.Request.EventRecipientSeparatorIndex(registration, out _) >= 0 &&
        (delivery.Message is { Kind: Elsa.Actors.Durable.Kinds.Event, ProjectedEvent: not null, InboxScope: Elsa.Actors.Storage.InboxKey.OccurrenceScope } ||
            delivery.Message is { Kind: Elsa.Actors.Durable.Kinds.Start, FoundationRootBinding: not null, Start: not null, InboxScope: 0 } creator &&
            creator.Id.StartsWith("event/", StringComparison.Ordinal) &&
            Elsa.Actors.Durable.FoundationRootCreator.IsGeneratedReference(creator.Id["event/".Length..]));

    private bool SupportsExplicitRootReply(Elsa.Actors.Durable.TurnOutcome outcome) =>
        outcome.Replied is [var reply] && reply is { FromFoundation: true } &&
        outcome.Consumed is [var delivery] && HasPublicEventReplyRoute(delivery) &&
        reply.Message == delivery.Message.InboxKey && reply.Route == delivery.ReplyRoute;

    private void RequireRootOutcome(Elsa.Actors.Durable.TurnOutcome outcome, Elsa.Actors.Durable.InstanceRow? previous, Elsa.Actors.Durable.Message input)
    {
        var inline = roots?.SupportsInlineStarts == true &&
            (input.Start?.FoundationInlineTenant is not null || previous?.FoundationInlineBirth is not null);
        if (inline && outcome.Row is null && !outcome.Durable &&
            outcome.Status is Elsa.Actors.Durable.InstanceStatus.Finished or Elsa.Actors.Durable.InstanceStatus.Faulted or Elsa.Actors.Durable.InstanceStatus.Cancelled)
            return;
        if (roots is not null && outcome.Sent.Any(IsAuthoredPublication))
        {
            // The store binds these effects in the same transaction as the checkpoint, using the qualified wait rows.
            outcome.FoundationRootPublications = outcome.Sent.Where(IsAuthoredPublication).ToArray();
            outcome.Sent.RemoveAll(IsAuthoredPublication);
        }

        if (roots?.SupportsChildren == true && outcome.Sent.Any(IsChildEffect))
        {
            // The qualified writer commits these rows. Their recipients obtain the stored envelope through polling.
            outcome.FoundationRootChildSends = outcome.Sent.Where(IsChildEffect).ToArray();
            outcome.Sent.RemoveAll(IsChildEffect);
            if (outcome.Row is { } childRow) outcome.Row = childRow with { CustomHandles = null };
        }

        var childCascade = roots?.SupportsChildren == true &&
            outcome.Row is { Status: Elsa.Actors.Durable.InstanceStatus.Cancelled, Jobs: null, Children: null } &&
            outcome.FoundationCascade is { Entries.Children.IsEmpty: false, Input: null };
        var workerCascade = roots is not null && !outcome.OpensPark &&
            outcome.Row is { Status: Elsa.Actors.Durable.InstanceStatus.Finished or Elsa.Actors.Durable.InstanceStatus.Faulted or Elsa.Actors.Durable.InstanceStatus.Cancelled, Jobs: null } &&
            outcome.FoundationCascade is { Input: null, Entries.Jobs.IsEmpty: false };
        if ((childCascade || workerCascade) && outcome.Row is { Cascade: not null } opening)
        {
            // This store persists the remaining registry and paging cursor beside the ended checkpoint.
            outcome.Sent.RemoveAll(message => message.Kind == Elsa.Actors.Durable.Kinds.Cascade);
            outcome.Row = opening with { Cascade = null };
        }
        var timedFault = outcome.Row is { Status: Elsa.Actors.Durable.InstanceStatus.Faulted } && rootTimedJobSettlement &&
            previous is not null && !outcome.OpensPark &&
            outcome.Consumed is [{ Durable: true, Message: var result }] &&
            Elsa.Actors.Durable.RootJobTicket.IsRecordedResult(result, previous) &&
            result.Read<Elsa.Actors.Durable.JobFinished>() is { Error: JobResultEncoding.DeadlineError, Result: null };
        var terminated = previous is not null && outcome.Row is { Status: Elsa.Actors.Durable.InstanceStatus.Cancelled } &&
            (input.Kind == Elsa.Actors.Durable.Kinds.Terminate && IsRootControl(input) ||
                roots?.SupportsChildren == true && input.FoundationRootChildInput);
        // A store that settles timed jobs commits a model's Faulted end, as the
        // in-memory reference does: its held callers are answered with that end (ReplySender.Release).
        var faulted = rootTimedJobSettlement && !outcome.OpensPark && outcome.Row is { Status: Elsa.Actors.Durable.InstanceStatus.Faulted };
        // A store whose roots end Cancelled commits the model's own Cancelled end, a step's Cancel (#6739), as it commits a Terminate.
        // Its cascade must name the committed child registry without the children whose final notice this turn consumes
        // (#6923), whether any child remains or none does. A child the turn itself started is withdrawn before the outcome is sealed.
        var cancelled = roots is not null && !terminated && !outcome.OpensPark &&
            outcome.Row is { Status: Elsa.Actors.Durable.InstanceStatus.Cancelled } cancelling && !IsRootControl(input) &&
            CascadesResidualChildren(outcome, previous, cancelling);
        // A Faulted end issues no job: a job its own turn started is dropped before the store sees it (its ticket and deadline
        // were never sent), and so is the generation it took.
        if (faulted && previous?.Jobs is null && outcome.Row is { } ended)
        {
            if (outcome.Sent.Count != 0 && Elsa.Actors.Durable.RootJobTicket.StartsTimedJobs(outcome.Sent, ended.Id, ended.Model, roots is not null)) outcome.Sent.Clear();
            if (outcome.Sent.Count == 0) outcome.Row = ended with { Jobs = null, NextJobGeneration = previous?.NextJobGeneration ?? 0 };
        }
        // A Terminate, or any end of the model's own, settles the root's outstanding timed jobs in its terminal commit.
        var finished = !outcome.OpensPark && outcome.Row is { Status: Elsa.Actors.Durable.InstanceStatus.Finished };
        var settlesJobs = (terminated || cancelled || faulted || finished) && rootTimedJobSettlement && previous is { Jobs: not null } &&
            outcome.Row is { Jobs: null, Cascade: null, Children: null } &&
            outcome.FoundationCascade is { Entries.Children.IsEmpty: true, Entries.Jobs.IsEmpty: false, Input: null } && outcome.Sent.Count == 0;
        if (outcome.Row is not { } next ||
            next.Status is not (Elsa.Actors.Durable.InstanceStatus.Running or Elsa.Actors.Durable.InstanceStatus.Finished) && !timedFault && !terminated && !faulted && !cancelled ||
            !SupportsSends(next) ||
            outcome.Held.Count != 0 || (issueSelf is null && outcome.CancelledRows.Any()) ||
            roots is null && (outcome.Subscribed.Count != 0 || outcome.Unsubscribed.Count != 0) ||
            outcome.Replied.Count != 0 && !SupportsExplicitRootReply(outcome) ||
            // Emitted output is live: the owner releases it to the callers it holds for the root, whichever turn consumed
            // their delivery, and drops it when it holds none (ReplySender.Release), as the in-memory reference does.
            outcome.FoundationCascade is not null && !settlesJobs && !childCascade || outcome.InMemory && !inline)
            throw new NotSupportedException("This provider supports checkpoint, journal and terminal cleanup for ordinary roots.");
        if (outcome.CancelledRows.Any()) outcome.FoundationSelfRecalls = outcome.CancelledRows.ToHashSet();

        static bool IsAuthoredPublication(Elsa.Actors.Durable.Message message) => message.FoundationPublish?.Authored is not null;

        static bool IsChildEffect(Elsa.Actors.Durable.Message message) =>
            message.BindFoundationChild || message.FoundationRootChildInput || message.CascadeOrigin || message.Kind == Elsa.Actors.Durable.Kinds.ChildFinished;

        bool SupportsSends(Elsa.Actors.Durable.InstanceRow row)
        {
            if (!rootTimedJobSettlement || issueSelf is null)
                return rootTimedJobSettlement && Elsa.Actors.Durable.RootJobTicket.StartsTimedPair(outcome.Sent, row.Id, row.Model) ||
                    outcome.Sent.All(message => SupportedSend(message, row));
            var jobSends = outcome.Sent.Where(Elsa.Actors.Durable.RootJobTicket.IsTimedSend).ToArray();
            return (jobSends.Length == 0 || Elsa.Actors.Durable.RootJobTicket.StartsTimedJobs(jobSends, row.Id, row.Model, roots is not null)) &&
                outcome.Sent.Where(message => !Elsa.Actors.Durable.RootJobTicket.IsTimedSend(message)).All(message => SupportedSend(message, row));
        }

        bool SupportedSend(Elsa.Actors.Durable.Message message, Elsa.Actors.Durable.InstanceRow row) =>
            rootJobHandle is not null && message.HasIssuedTicket && Elsa.Actors.Durable.RootJobTicket.Read(message, row.Id, row.Model) is not null ||
            issueSelf is { } issuer && Elsa.Actors.Durable.FoundationSelfSend.IsSelfInput(message, row.Id, row.Creation);
    }

    /// <summary>Whether a cancelling turn's cascade names, in order, the stored registry less the final notices it consumes.</summary>
    internal static bool CascadesResidualChildren(Elsa.Actors.Durable.TurnOutcome outcome, Elsa.Actors.Durable.InstanceRow? previous, Elsa.Actors.Durable.InstanceRow next) =>
        Elsa.Actors.Durable.ChildRegistry.Residual(previous?.Children,
                outcome.Consumed.Where(delivery => delivery.Durable).Select(delivery => delivery.Message), next.Id, next.Creation)
            .SequenceEqual(outcome.FoundationCascade?.Entries.Children ?? []);

    private bool CanSettleParkedTimedJob(Elsa.Actors.Durable.InstanceRow row, Elsa.Actors.Durable.Delivery delivery) =>
        roots is not null && rootTimedJobSettlement && IsRootParked(row) &&
        row is { Creation: 1, FoundationDispatchHeader: not null } &&
        Elsa.Actors.Durable.RootJobTicket.IsCompletion(delivery, row, timed: true);

    private Elsa.Actors.Durable.TurnOutcome SettleParkedTimedJob(Elsa.Actors.Durable.TurnInput input, Elsa.Actors.Durable.InstanceRow row, Elsa.Actors.Durable.Delivery delivery)
    {
        var original = delivery.Original!;
        var ticket = original.Read<Elsa.Actors.Durable.JobTicket>();
        return new(input.Actor)
        {
            Status = row.Status, Revision = row.Revision, Consumed = [delivery], Cancelled = [Elsa.Actors.Storage.InboxKey.Issued(ticket.Timer!)],
            Command = new SaveParkedJobResult(CompletionOf(delivery), row.Revision)
        };
    }

    private static RootJobCompletion CompletionOf(Delivery delivery) =>
        new((delivery.Original! with { }).AsEngineTicket(), (delivery.Message with { }).AsEngineTicket(), delivery.CompletedAt);

    private Elsa.Actors.Durable.TurnOutcome? SettleRootTimedJob(Elsa.Actors.Durable.TurnInput input)
    {
        if (!rootTimedJobSettlement || input.Row is not { Status: Elsa.Actors.Durable.InstanceStatus.Running, Creation: 1 } row ||
            input.Taken is not [{ Durable: true } item]) return null;
        if (Elsa.Actors.Durable.RootJobTicket.IsCompletion(item, row, timed: true))
        {
            var original = item.Original!;
            var ticket = original.Read<JobTicket>();
            var ended = SettleJob(input, row, item.Message.Read<JobFinished>(), original.JobGeneration, ticket.Timer, cancel: false, root: true);
            ended.Command = new RecordJobResult(new(ticket.Key, original.JobGeneration), ticket.Deadline!.Value, CompletionOf(item), row.Revision);
            return ended;
        }
        if (item.Message is { Kind: Elsa.Actors.Durable.Kinds.JobDeadline, Due: { } due } deadline &&
            deadline.Read<Elsa.Actors.Durable.JobDeadline>() is { Key: var key } && Elsa.Actors.Durable.JobRegistry.Generation(row, key) is { } generation &&
            deadline.WithoutTicketAuthority() == Elsa.Actors.Durable.RootJobTicket.Deadline(row.Id, key, generation, due))
        {
            var timedOut = SettleJob(input, row, new JobFinished(key, null, JobResultEncoding.DeadlineError), generation, null, cancel: true, root: true);
            timedOut.Command = new RecordJobResult(new(key, generation), due, completion: null, row.Revision);
            return timedOut;
        }
        return null;
    }
}
