using Contract = Elsa.Workflows.Engine.Contracts;
using Durable = Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>Qualified read results supplied by the store for a generated root. Reads belong to the
/// same admitted creation or loaded revision as the envelope or checkpoint passed here.</summary>
internal interface IRootDispatchHeaders
{
    (string Tenant, string Reference) Creator(Elsa.Workflows.Engine.Durable.Message creator);
    Elsa.Workflows.Engine.Durable.FoundationDispatchHeader Checkpoint(Elsa.Workflows.Engine.Durable.InstanceRow row);
    Func<Elsa.Workflows.Engine.Durable.StartSpec, object, bool>? ValidateInlineMaterial => null;
    object? InlineIssuer => null;
    bool SupportsInlineStarts => ValidateInlineMaterial is not null;
    bool AllowsWriteFreeInlineCompletion(string tenant) => true;
    bool SupportsChildren => false;
    Func<string, string>? ChildMessageHandle => null;
    string? ChildReference(string tenant, Elsa.Workflows.Engine.Durable.CreationAddress address) => null;
    bool SettlesEndedMailbox { get; }
}

internal sealed partial class ActorAdapter
{
    private Contract.ActorHeader RootStartHeader(Elsa.Workflows.Engine.Durable.TurnInput input)
    {
        var spec = input.Spec!;
        var (tenant, reference) = roots!.Creator(input.Taken[input.From].Message);
        return new(new(reference), spec.Model, tenant, Contract.ActorStatus.Running, null,
            RootParent(tenant, spec.Parent, spec.ParentCreation), null, spec.Definition, StartLabels.Decode(spec.Labels));
    }

    private Contract.ActorHeader RootHeader(Elsa.Workflows.Engine.Durable.InstanceRow row)
    {
        var metadata = row.FoundationDispatchHeader ?? roots!.Checkpoint(row);
        return new(new(metadata.Reference), row.Model, metadata.Tenant, (Contract.ActorStatus)row.Status, row.Fault,
            RootParent(metadata.Tenant, row.Parent, row.ParentCreation), metadata.Terminal?.At, metadata.Header.TypeData, metadata.Header.Labels);
    }

    private Contract.ActorRef? RootParent(string tenant, string? parent, long creation) =>
        parent is not null && roots!.ChildReference(tenant, new(parent, creation)) is { } reference ? new(reference) : null;

    private static bool IsRootControl(Elsa.Workflows.Engine.Durable.Message message) => message is
    {
        Kind: Elsa.Workflows.Engine.Durable.Kinds.Suspend or Elsa.Workflows.Engine.Durable.Kinds.Resume or Elsa.Workflows.Engine.Durable.Kinds.Terminate or Elsa.Workflows.Engine.Durable.Kinds.Delete,
        InboxScope: Elsa.Workflows.Engine.Durable.InboxKey.FoundationOccurrenceScope, StorageId: not null, TargetCreation: 1, KeepUntil: not null,
        Operator: { Selection: null, RecoverMode: null, RecoverHandles: null },
        Start: null, Payload: null, EventMatch: null, Sender: null, SenderCreation: 0, ActorAuthored: false, JobGeneration: 0
    } && (message.Kind == Elsa.Workflows.Engine.Durable.Kinds.Delete
            // S5b-3b: a Delete names the root's terminal mark, or the Park of a parked root.
            ? (message.Operator.QualifiedTerminal is not null) != (message.Operator.RootParkMark is not null)
            : message.Operator.QualifiedTerminal is null)
        && (message.ReplyTo is not null) == message.Operator.RootHeldReply
        && (message.ReplyTo is null || message.Kind is Elsa.Workflows.Engine.Durable.Kinds.Terminate or Elsa.Workflows.Engine.Durable.Kinds.Delete &&
            Elsa.Workflows.Engine.Durable.ReplyTo.Parse(message.ReplyTo) is { BeforeCommit: false })
        && (message.Operator.RootThenDelete ? message.Kind == Elsa.Workflows.Engine.Durable.Kinds.Terminate && message.Operator.DeleteTarget is not null
            : message.Operator.DeleteTarget is null);

    private bool IsRootRecover(Elsa.Workflows.Engine.Durable.Message message) => roots is not null && message is
    {
        Kind: Contract.Kinds.Recover, InboxScope: Elsa.Workflows.Engine.Durable.InboxKey.FoundationOccurrenceScope, StorageId: not null, TargetCreation: 1,
        KeepUntil: not null, ReplyTo: null, Start: null, Payload: null, EventMatch: null, Sender: null, SenderCreation: 0,
        ActorAuthored: false, JobGeneration: 0,
        Operator: { Selection: null, RecoverMode: Elsa.Workflows.Engine.Durable.ParkRecoveryMode.Resume or Elsa.Workflows.Engine.Durable.ParkRecoveryMode.Retry, RecoverHandles: null, QualifiedTerminal: null,
            DeleteTarget: null, RootThenDelete: false, RootHeldReply: false, RootParkMark: not null, RootParkWindow: >= 0, RootParkFacts: not null }
    };

    // One page of a qualified root's kept set resolves in one fenced commit: the store restores the arrivals and clears the
    // fault input. Any other case keeps the Park, consumes the command and journals a refusal at the next revision.
    private Elsa.Workflows.Engine.Durable.TurnOutcome RecoverRootPark(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.InstanceRow row, Elsa.Workflows.Engine.Durable.Delivery recover)
    {
        var message = recover.Message;
        var command = message.Operator!;
        var facts = command.RootParkFacts!;
        var retriesFailed = facts.RestoresFailedDelivery(command);
        var rearms = new List<Elsa.Workflows.Engine.Durable.ParkTimerRecipe>();
        var subscriptions = new List<Elsa.Workflows.Engine.Durable.SubscriptionRow>();
        var reason = message.Target.Id != row.Id || row.Creation != 1 ? "target"
            : row is not { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted, Retired: false, Suspended: false } ||
                facts.Mark != command.RootParkMark ? "selection"
            : facts.Clearing is not null ? "clearing"
            : command.RecoverMode == Elsa.Workflows.Engine.Durable.ParkRecoveryMode.Retry && !retriesFailed ? "failed-delivery"
            : !facts.Page.Fits ? "page"
            : !CanRecoverRootWaits(row, facts, rearms, subscriptions) ? "plan" : null;
        return Outcome(reason, reason is null && rearms.Count != 0 ? rearms.ToArray() : null);

        Elsa.Workflows.Engine.Durable.TurnOutcome Outcome(string? refusal, Elsa.Workflows.Engine.Durable.ParkTimerRecipe[]? recipes)
        {
            var revision = checked(row.Revision + 1);
            var next = refusal is null ? row with
                { Status = Elsa.Workflows.Engine.Durable.InstanceStatus.Running, Fault = null, Jobs = facts.RemainingJobs, Revision = revision }
                : row with { Revision = revision };
            return new(input.Actor)
            {
                Expected = row.Revision, Row = next, Revision = revision, Status = next.Status, Consumed = [recover],
                FoundationRootTimerRearms = recipes,
                Subscribed = refusal is null ? subscriptions : [],
                Journal = refusal is null
                    ? Elsa.Workflows.Engine.Durable.Json.Write(new { Outcome = "recovered", Operation = message.Id, Restored = facts.Page.Rows + (retriesFailed ? 1 : 0), Cleared = facts.Consumed - (retriesFailed ? 1 : 0), AlreadyRearmed = 0 })
                    : Elsa.Workflows.Engine.Durable.Json.Write(new { Outcome = "refused", Operation = message.Id, Reason = refusal })
            };
        }
    }

    // What an operator's command does to a failed workflow. A Terminate or Delete that names its park ends the workflow when one commit can
    // clear everything that the workflow keeps. Otherwise it clears the first page and answers "started", and each reminder to itself clears
    // the next one. Any other command is refused with a reason in the journal, and the workflow stays as it is: "parked" for one that names no
    // park, "selection" for one that names an earlier park, "outstanding" while the workflow has work that its end can't settle, and "clearing"
    // for one that names a park that is being cleared.
    private Elsa.Workflows.Engine.Durable.TurnOutcome? RefuseOnParkedRoot(Elsa.Workflows.Engine.Durable.TurnInput input)
    {
        if (roots is null || input.Row is not
            { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted, Retired: false, Creation: 1, FoundationDispatchHeader: { Terminal: null } header } row ||
            input.Taken is not [{ Durable: true, Message: var control } refused] ||
            !(IsRootControl(control) || roots.SupportsChildren && control is
                { Kind: Elsa.Workflows.Engine.Durable.Kinds.Terminate, Operator.RootParkMark: not null } && MatchesRootChildInput(row, control)) ||
            control.Target.Id != row.Id) return null;
        var revision = checked(row.Revision + 1);
        var (mark, facts, clear) = (control.Operator!.RootParkMark, control.Operator.RootParkFacts, control.Operator.RootParkClear);
        var deletes = control.Kind == Elsa.Workflows.Engine.Durable.Kinds.Delete || control.Operator.RootThenDelete;
        var reason = control.Kind is not (Elsa.Workflows.Engine.Durable.Kinds.Terminate or Elsa.Workflows.Engine.Durable.Kinds.Delete) || mark is null || facts is null ? "parked"
            : clear ? facts.Clearing != control.Id || facts.Mark != mark ? "selection" : null
            : facts.Clearing is not null ? "clearing" : facts.Mark != mark ? "selection"
            : facts.Outstanding || deletes && (facts.Residue || roots.SupportsChildren && row.Parent is not null) ? "outstanding" : null;
        // S5b-3b: a Delete runs ProtectsDeletion at its Open, as the in-memory OpenParkDelete does. A protected root, or one
        // whose protection cannot be read, is refused with its Park and kept rows as they are. A single page is its own Open.
        if (reason is null && !clear && control.Kind == Elsa.Workflows.Engine.Durable.Kinds.Delete)
            reason = DeletionRefusal(RootHeader(row), row.State, input.Services.Now) switch
            {
                null => null, "Protected" => "protected", _ => "unavailable"
            };
        if (reason is null && !facts!.Page.Fits)
        {
            var page = new Elsa.Workflows.Engine.Durable.TurnOutcome(input.Actor)
            {
                Expected = row.Revision, Row = row with { Revision = revision }, Revision = revision, Status = row.Status, Consumed = [refused],
                Journal = clear ? null : Elsa.Workflows.Engine.Durable.Json.Write(new { Outcome = "clearing", Operation = control.Id, Cleared = facts.Page.Rows })
            };
            page.ReplyTo(refused, "started");
            return page;
        }
        if (reason is null)
        {
            var cleared = facts!.Cleared + facts.Page.Rows;
            if (control.Kind == Elsa.Workflows.Engine.Durable.Kinds.Delete) return DeleteParkedRoot(input, row, refused, cleared, clear);
            var ended = row with
            {
                Status = Elsa.Workflows.Engine.Durable.InstanceStatus.Cancelled, Suspended = false, Revision = revision,
                FoundationDispatchHeader = header with { RefreshTerminal = true }
            };
            // S5b-3a: a Terminate-then-delete retires the ended root in the same commit, unless the row is protected then;
            // a protected row is terminated and kept, as the in-memory drain's Complete does.
            var kept = control.Operator.RootThenDelete && DeletionRefusal(RootHeader(ended), row.State, input.Services.Now) is not null;
            if (control.Operator.RootThenDelete && !kept)
            {
                var marker = Elsa.Workflows.Engine.Durable.CreationProtocol.Retire(row with { Status = Elsa.Workflows.Engine.Durable.InstanceStatus.Cancelled });
                var deleted = new Elsa.Workflows.Engine.Durable.TurnOutcome(input.Actor)
                {
                    Row = marker, Expected = row.Revision, Revision = marker.Revision, Status = marker.Status, Consumed = [refused],
                    Journal = """["delete"]""", Delete = true, Unsubscribe = true
                };
                deleted.ReplyTo(refused, "deleted");
                return deleted;
            }
            var terminated = new Elsa.Workflows.Engine.Durable.TurnOutcome(input.Actor)
            {
                Expected = row.Revision, Row = ended, Revision = revision, Status = ended.Status, Consumed = [refused], Unsubscribe = true,
                Journal = kept ? Elsa.Workflows.Engine.Durable.Json.Write(new { Outcome = "protected", Disposition = "terminated", Operation = control.Id, Cleared = cleared })
                    : Elsa.Workflows.Engine.Durable.Json.Write(new { Outcome = "terminated", Operation = control.Id, Cleared = cleared })
            };
            if (roots.SupportsChildren && ended.Parent is not null)
            {
                if (row.Children is not null || row.Jobs is not null)
                    Elsa.Workflows.Engine.Durable.CascadeProtocol.Open(terminated, Elsa.Workflows.Engine.Durable.CascadeRegistry.From(row));
                terminated.Sent.Add(Elsa.Workflows.Engine.Durable.FoundationChildNotice.Create(ended, null, final: true));
                RequireRootOutcome(terminated, row, control);
                terminated.ClearsPrivateTimersOnEnd = issueSelf is not null;
            }
            terminated.ReplyTo(refused, kept ? "terminated and kept" : "terminated");
            return terminated;
        }
        var outcome = new Elsa.Workflows.Engine.Durable.TurnOutcome(input.Actor)
        {
            Expected = row.Revision, Row = row with { Revision = revision }, Revision = revision, Status = row.Status, Consumed = [refused],
            Journal = Elsa.Workflows.Engine.Durable.Json.Write(new { Outcome = "refused", Operation = control.Id, Reason = reason })
        };
        if (control.ReplyTo is not null)
            outcome.ReplyTo(refused, new Elsa.Workflows.Engine.Durable.CreationResult(input.Actor, reason switch
            {
                "selection" => "StaleSelection", "outstanding" => "ParkOutstanding", "clearing" => "ResolutionOpen",
                "protected" => "Protected", "unavailable" => "ProtectionUnavailable", _ => "Parked"
            }, control.TargetCreation, row.Creation), creationRefusal: true);
        return outcome;
    }

    // S5b-3b: a Delete of a parked root has no end of its own (observability, "Delete during a drain"). The commit that
    // leaves nothing kept retires the root still Faulted. A single page checked protection at its Open; the last page of a
    // clearing runs ProtectsDeletion once more, as the in-memory Complete does. Protection that appeared during the clearing
    // resolves the Park as a discard would (DT-4, the end state only): Faulted under a new terminal mark, journalled as
    // protected. An answer that cannot be read neither deletes nor discards: the control is refused as "unavailable", the
    // clearing stays open, and the store inserts the next control, due after a capped backoff.
    private Elsa.Workflows.Engine.Durable.TurnOutcome DeleteParkedRoot(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.InstanceRow row, Elsa.Workflows.Engine.Durable.Delivery command, long cleared,
        bool completes)
    {
        var revision = checked(row.Revision + 1);
        var protection = completes ? DeletionRefusal(RootHeader(row), row.State, input.Services.Now) : null;
        if (protection is null)
        {
            var marker = Elsa.Workflows.Engine.Durable.CreationProtocol.Retire(row);
            var deleted = new Elsa.Workflows.Engine.Durable.TurnOutcome(input.Actor)
            {
                Row = marker, Expected = row.Revision, Revision = marker.Revision, Status = marker.Status, Consumed = [command],
                Journal = """["delete"]""", Delete = true, Unsubscribe = true
            };
            deleted.ReplyTo(command, "deleted");
            return deleted;
        }
        var unavailable = protection != "Protected";
        var facts = command.Message.Operator!.RootParkFacts!;
        return new Elsa.Workflows.Engine.Durable.TurnOutcome(input.Actor)
        {
            Expected = row.Revision, Row = row with
            {
                Revision = revision,
                FoundationDispatchHeader = unavailable ? row.FoundationDispatchHeader
                    : row.FoundationDispatchHeader! with { RefreshTerminal = true }
            },
            Revision = revision, Status = row.Status, Consumed = [command], Unsubscribe = !unavailable,
            Journal = unavailable
                ? facts.StopsForUnreadableProtection ? Elsa.Workflows.Engine.Durable.FoundationRootParkFacts.ProtectionStopped(command.Message.Id, facts.Cleared)
                    : Elsa.Workflows.Engine.Durable.FoundationRootParkFacts.ProtectionRefusal(command.Message.Id)
                : Elsa.Workflows.Engine.Durable.Json.Write(new { Outcome = "protected", Disposition = "discarded", Operation = command.Message.Id, Cleared = cleared })
        };
    }

    // An ended root settles a command which names its old Park without a journal entry. A recovered root must
    // also refuse the old selection, but its running checkpoint records the outcome before releasing the caller.
    private Elsa.Workflows.Engine.Durable.TurnOutcome? RefuseStaleParkCommand(Elsa.Workflows.Engine.Durable.TurnInput input)
    {
        if (roots is null ||
            input.Row is not { Retired: false, Creation: 1, FoundationDispatchHeader: { } header } row ||
            input.Taken is not [{ Durable: true, Message: { Operator.RootParkMark: not null } control }] ||
            !IsRootControl(control) || control.Target.Id != row.Id) return null;
        if (row.Status != Elsa.Workflows.Engine.Durable.InstanceStatus.Running)
            return header.Terminal is not null ? Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, "StaleSelection") : null;
        if (header.Terminal is not null ||
            control is not { Kind: Elsa.Workflows.Engine.Durable.Kinds.Terminate or Elsa.Workflows.Engine.Durable.Kinds.Delete, Operator.RootParkClear: false }) return null;
        var refused = Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, "StaleSelection");
        refused.Revision = checked(row.Revision + 1);
        refused.Expected = row.Revision;
        refused.Row = row with { Revision = refused.Revision };
        refused.Journal = Elsa.Workflows.Engine.Durable.Json.Write(new { Outcome = "refused", Operation = control.Id, Reason = "selection" });
        return refused;
    }

    private bool CanRecoverRootWaits(Elsa.Workflows.Engine.Durable.InstanceRow row, Elsa.Workflows.Engine.Durable.FoundationRootParkFacts facts,
        List<Elsa.Workflows.Engine.Durable.ParkTimerRecipe> rearms, List<Elsa.Workflows.Engine.Durable.SubscriptionRow> subscriptions)
    {
        if (roots is not null && row is { FoundationNullState: true, Parent: null })
        {
            if (facts.KeepsInlineRetry)
                return facts.InlineRetry is { } retry && issueSelf is { } issuer && Elsa.Workflows.Engine.Durable.FoundationInlineRetry.Matches(issuer, row, retry);
            // A first-turn inline Park has no ordinary creator. A later Park can follow a valid null checkpoint.
            if (facts.Mark?.Revision == 1 && !facts.KeepsQueuedCreator) return false;
        }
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
                    plan.Subscriptions.Count > Elsa.Workflows.Engine.Durable.InMemoryStore.MaxRestoreWaits - plan.Timers.Count - plan.Jobs.Count)
                    return false;
                var keeping = plan.Subscriptions.Count(subscription => subscription.Keep);
                subscriptionBytes = Elsa.Workflows.Engine.Durable.InMemoryStore.SubscriptionRestoreBytes(plan.Subscriptions.Count, keeping);
                if (timerBytes + subscriptionBytes > Elsa.Workflows.Engine.Durable.InMemoryStore.MaxRestoreBytes)
                    return false;
                var distinct = new HashSet<(string Key, string Wait)>();
                foreach (var subscription in plan.Subscriptions)
                {
                    if (subscription.Key is null || subscription.Wait is null ||
                        !Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsLiveWaitName(subscription.Key) || !Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsLiveWaitName(subscription.Wait) ||
                        !distinct.Add((subscription.Key, subscription.Wait))) return false;
                    subscriptions.Add(new(header.Tenant + "_" + subscription.Key, row.Id, subscription.Wait, Creation: row.Creation)
                        { Tenant = header.Tenant, FoundationKeepsEvents = subscription.Keep });
                }
            }
            var registered = Elsa.Workflows.Engine.Durable.JobRegistry.Read(row.Jobs);
            if (registered.Count == 0) return plan.Jobs.Count == 0;
            if (roots is not null)
                return plan.Jobs.Count == registered.Count && plan.Jobs.Count <= Elsa.Workflows.Engine.Durable.InMemoryStore.MaxRestoreWaits &&
                    Elsa.Workflows.Engine.Durable.InMemoryStore.FitsRegisteredParkJobRecipes(row, registered,
                        plan.Jobs.Select(job => new Elsa.Workflows.Engine.Durable.ParkJobRecipe(job.Key, job.Arguments, job.Deadline, job.Pool)),
                        timerBytes + subscriptionBytes);
            return registered is [var job] && plan.Jobs is [var recipe] && job.Key == recipe.Key &&
                job.Generation >= 0 && job.Generation < (row.NextJobGeneration ?? 1) &&
                Elsa.Workflows.Engine.Durable.InMemoryStore.FitsSingleParkJobRecipe(row, new(recipe.Key, recipe.Arguments, recipe.Deadline, recipe.Pool), timerBytes + subscriptionBytes);
        }
        catch (Exception) { return false; }
    }

    private bool CanRecoverTimers(Elsa.Workflows.Engine.Durable.InstanceRow row, Elsa.Workflows.Engine.Durable.FoundationRootParkFacts facts,
        IReadOnlyList<Contract.TimerSpec> timers, int jobs, List<Elsa.Workflows.Engine.Durable.ParkTimerRecipe> rearms, out long bytes)
    {
        bytes = 0;
        if (timers.Count == 0) return true;
        if (roots is null || issueSelf is not { } issuer || facts.Timers is null ||
            timers.Count > Elsa.Workflows.Engine.Durable.InMemoryStore.MaxRestoreWaits - jobs) return false;

        var kept = facts.Timers.ToDictionary(timer => timer.Id, StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var timer in timers)
        {
            if (timer.Id is null || timer.Kind is null || !names.Add(timer.Id)) return false;
            var envelope = Elsa.Workflows.Engine.Durable.FoundationSelfSend.Create(row.Id, row.Creation, timer.Id, timer.Kind, timer.Payload, timer.Due);
            if (!Elsa.Workflows.Engine.Durable.FoundationSelfSend.IsSelfInput(envelope, row.Id, row.Creation) ||
                !Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsComposed(envelope))
                return false;
            var recipe = new Elsa.Workflows.Engine.Durable.ParkTimerRecipe(timer.Id, timer.Kind, timer.Payload, timer.Due);
            bytes += recipe.RestoreBytes;
            if (kept.TryGetValue(timer.Id, out var pending))
            {
                if (pending != envelope) return false;
            }
            else if (Elsa.Workflows.Engine.Durable.FoundationSelfSend.HasTimerTag(issuer.Handle, Elsa.Workflows.Engine.Durable.CreationProtocol.Origin(row.Id, row.Creation), timer.Id)) rearms.Add(recipe);
            else return false;
            if (bytes > Elsa.Workflows.Engine.Durable.InMemoryStore.MaxRestoreBytes) return false;
        }
        return true;
    }

    private Elsa.Workflows.Engine.Durable.TurnOutcome? SettleRootDeletion(Elsa.Workflows.Engine.Durable.TurnInput input)
    {
        if (input.Taken is not [{ Durable: true, Message: { Operator: { } command } message }] ||
            message.Kind != Elsa.Workflows.Engine.Durable.Kinds.Delete && !command.RootThenDelete) return null;
        var row = input.Row;
        if (row is not { Creation: 1, Retired: false, Children: null, Jobs: null, FoundationDispatchHeader: { } header } ||
            row.Parent is not null && (roots?.SupportsChildren != true || row.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running) ||
            RootActor(row.Model) is null || row.Id != message.Target.Id || message.TargetCreation != row.Creation ||
            (command.RootThenDelete ? command.DeleteTarget != header.Reference : header.Terminal is null || header.Terminal != command.QualifiedTerminal))
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, "StaleSelection");
        if (row.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running)
            return command.RootThenDelete ? null : Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, "StaleSelection");
        if (header.Terminal is null)
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, "StaleSelection");

        var current = RootHeader(row);
        var now = input.Services.Now;
        var externalGuard = RootActor(row.Model) as Contract.IActorTerminalDeletionGuard;
        if (externalGuard is not { HasExternalDeletionGuard: true } && DeletionRefusal(current, row.State, now) is { } protection)
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, protection);
        var marker = Elsa.Workflows.Engine.Durable.CreationProtocol.Retire(row);
        var outcome = new Elsa.Workflows.Engine.Durable.TurnOutcome(input.Actor)
        {
            Row = marker, Expected = row.Revision, Revision = marker.Revision, Status = marker.Status,
            Consumed = [.. input.Taken], Journal = """["delete"]""", Delete = true, Unsubscribe = true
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

                return refusal is null ? outcome : Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, refusal);
            };
        outcome.ReplyTo(input.Taken[0], "deleted");
        return outcome;
    }

    private static bool MatchesRootChildInput(Elsa.Workflows.Engine.Durable.InstanceRow? row, Elsa.Workflows.Engine.Durable.Message message) =>
        message.FoundationRootChildInput && row is { Parent: not null } child &&
        message.Target.Id == child.Id && message.TargetCreation == child.Creation &&
        message.Sender == child.Parent && message.SenderCreation == child.ParentCreation;

    private Elsa.Workflows.Engine.Durable.TurnOutcome RefuseRootInput(Elsa.Workflows.Engine.Durable.TurnInput input, string reason)
    {
        var refused = Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, input.Row, input.Taken, reason);
        // A creator rejected before its first checkpoint and an auxiliary direct input both need a
        // fenced inbox disposition without running any actor or editing its checkpoint.
        if (auxiliaryActor is not null && input.Taken is [{ Durable: true, Message: var message }] &&
            (input.Row is null && message is { InboxScope: 0, Start: not null, FoundationRootBinding: not null } ||
                RefusesAuxiliaryInput(input.Row, input.Taken[0])))
            refused.FoundationRootRefusedInput = message;
        return refused;
    }

    private string? RootRefusal(Elsa.Workflows.Engine.Durable.TurnInput input)
    {
        var auxiliary = IsAuxiliary(input.Row?.Model ?? input.Spec?.Model);
        if (input.Row is { Status: not Elsa.Workflows.Engine.Durable.InstanceStatus.Running }) return "Ended";
        if (input.Row is { } row && (row.Creation != 1 || row.Retired ||
            row.ParkRecovery is not null || row.ParkCohort is not null || row.ParkDiscard is not null || row.Cascade is not null ||
            rootJobHandle is null && row.Jobs is not null || roots?.SupportsChildren != true && (row.Children is not null || row.Parent is not null)))
            return "RootDispatchUnavailable";

        if (input.Row is not null && input.Taken is [var command] && command.Durable && IsRootControl(command.Message) &&
            command.Message.Target.Id == input.Actor) return null;

        if (rootJobHandle is not null && input.Row is { } bound && input.Taken is [var job] &&
            (Elsa.Workflows.Engine.Durable.RootJobTicket.IsCompletion(job, bound) ||
                rootTimedJobSettlement && job.Durable && Elsa.Workflows.Engine.Durable.RootJobTicket.IsRecordedResult(job.Message, bound))) return null;

        foreach (var delivery in input.Taken)
        {
            var message = delivery.Message;
            if (!auxiliary && roots?.SupportsInlineStarts == true && !delivery.Durable && input.Row is null &&
                input.Taken.Count == 1 && message.Start?.FoundationInlineTenant is { } tenant &&
                message.FoundationRootBinding is { } identity && tenant == identity.Tenant && identity.Actor == input.Actor &&
                message.Target.Id == input.Actor && message.InboxKey == new Elsa.Workflows.Engine.Durable.InboxKey("root:" + input.Actor) &&
                message.Start is { Ephemeral: true, Parent: null, Creation: { Generation: 1, Previous: 0 } } &&
                message is { Kind: Elsa.Workflows.Engine.Durable.Kinds.Start, TargetCreation: 1, Sender: null, Due: null, KeepUntil: null,
                    Operator: null, ActorAuthored: false, BindFoundationChild: false } &&
                (message.ReplyTo is null || rootHeldReplies && delivery.ReplyTenant == tenant))
                continue;
            if (issueSelf is not null && input.Row is { } issuer &&
                (delivery.Durable || roots?.SupportsInlineStarts == true && issuer.FoundationInlineBirth is not null) &&
                Elsa.Workflows.Engine.Durable.FoundationSelfSend.IsSelfInput(message, issuer.Id, issuer.Creation)) continue;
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
                    message.Start.Parent is not null && !childStart || message.InboxScope != 0 || message.Kind != Elsa.Workflows.Engine.Durable.Kinds.Start || message.StorageId != "root:" + input.Actor)
                    return "RootDispatchUnavailable";
            }
            else if (message.InboxScope != Elsa.Workflows.Engine.Durable.InboxKey.FoundationOccurrenceScope || message.StorageId is null ||
                message.Kind.StartsWith("engine.", StringComparison.Ordinal))
                return "RootDispatchUnavailable";
        }
        return null;
    }

    private bool HasPublicEventReplyRoute(Elsa.Workflows.Engine.Durable.Delivery delivery) =>
        roots is not null && rootHeldReplies && delivery.Durable &&
        delivery.ReplyRoute is { Tenant: not null } route &&
        Elsa.Workflows.Engine.Durable.ReplyTo.Parse(route.Address) is { Node.Length: > 0, Request: var registration, Deadline: > 0 } &&
        Elsa.Workflows.Engine.Durable.Request.EventRecipientSeparatorIndex(registration, out _) >= 0 &&
        (delivery.Message is { Kind: Elsa.Workflows.Engine.Durable.Kinds.Event, ProjectedEvent: not null, InboxScope: Elsa.Workflows.Engine.Durable.InboxKey.FoundationOccurrenceScope } ||
            delivery.Message is { Kind: Elsa.Workflows.Engine.Durable.Kinds.Start, FoundationRootBinding: not null, Start: not null, InboxScope: 0 } creator &&
            creator.Id.StartsWith("event/", StringComparison.Ordinal) &&
            Elsa.Workflows.Engine.Durable.FoundationRootCreator.IsGeneratedReference(creator.Id["event/".Length..]));

    private bool SupportsExplicitRootReply(Elsa.Workflows.Engine.Durable.TurnOutcome outcome) =>
        outcome.Replied is [var reply] && reply is { FromFoundation: true } &&
        outcome.Consumed is [var delivery] && HasPublicEventReplyRoute(delivery) &&
        reply.Message == delivery.Message.InboxKey && reply.Route == delivery.ReplyRoute;

    private void RequireRootOutcome(Elsa.Workflows.Engine.Durable.TurnOutcome outcome, Elsa.Workflows.Engine.Durable.InstanceRow? previous, Elsa.Workflows.Engine.Durable.Message input)
    {
        var inline = roots?.SupportsInlineStarts == true &&
            (input.Start?.FoundationInlineTenant is not null || previous?.FoundationInlineBirth is not null);
        if (inline && outcome.Row is null && !outcome.Durable &&
            outcome.Status is Elsa.Workflows.Engine.Durable.InstanceStatus.Finished or Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted or Elsa.Workflows.Engine.Durable.InstanceStatus.Cancelled)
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
            outcome.Row is { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Cancelled, Jobs: null, Children: null } &&
            outcome.FoundationCascade is { Entries.Children.IsEmpty: false, Input: null };
        var workerCascade = roots is not null && !outcome.OpensPark &&
            outcome.Row is { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Finished or Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted or Elsa.Workflows.Engine.Durable.InstanceStatus.Cancelled, Jobs: null } &&
            outcome.FoundationCascade is { Input: null, Entries.Jobs.IsEmpty: false };
        if ((childCascade || workerCascade) && outcome.Row is { Cascade: not null } opening)
        {
            // This store persists the remaining registry and paging cursor beside the ended checkpoint.
            outcome.Sent.RemoveAll(message => message.Kind == Elsa.Workflows.Engine.Durable.Kinds.Cascade);
            outcome.Row = opening with { Cascade = null };
        }
        var timedFault = outcome.Row is { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted } && rootTimedJobSettlement &&
            previous is not null && !outcome.OpensPark &&
            outcome.Consumed is [{ Durable: true, Message: var result }] &&
            Elsa.Workflows.Engine.Durable.RootJobTicket.IsRecordedResult(result, previous) &&
            result.Read<Elsa.Workflows.Engine.Durable.JobFinished>() is { Error: "timeout", Result: null };
        var terminated = previous is not null && outcome.Row is { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Cancelled } &&
            (input.Kind == Elsa.Workflows.Engine.Durable.Kinds.Terminate && IsRootControl(input) ||
                roots?.SupportsChildren == true && input.FoundationRootChildInput);
        // A store that settles timed jobs commits a model's Faulted end, as the
        // in-memory reference does: its held callers are answered with that end (ReplySender.Release).
        var faulted = rootTimedJobSettlement && !outcome.OpensPark && outcome.Row is { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted };
        // A store whose roots end Cancelled commits the model's own Cancelled end, a step's Cancel (#6739), as it commits a Terminate.
        // Its cascade must name the committed child registry without the children whose final notice this turn consumes
        // (#6923), whether any child remains or none does. A child the turn itself started is withdrawn before the outcome is sealed.
        var cancelled = roots is not null && !terminated && !outcome.OpensPark &&
            outcome.Row is { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Cancelled } cancelling && !IsRootControl(input) &&
            CascadesResidualChildren(outcome, previous, cancelling);
        // A Faulted end issues no job: a job its own turn started is dropped before the store sees it (its ticket and deadline
        // were never sent), and so is the generation it took.
        if (faulted && previous?.Jobs is null && outcome.Row is { } ended)
        {
            if (outcome.Sent.Count != 0 && Elsa.Workflows.Engine.Durable.RootJobTicket.StartsTimedJobs(outcome.Sent, ended.Id, ended.Model, roots is not null)) outcome.Sent.Clear();
            if (outcome.Sent.Count == 0) outcome.Row = ended with { Jobs = null, NextJobGeneration = previous?.NextJobGeneration ?? 0 };
        }
        // A Terminate, or any end of the model's own, settles the root's outstanding timed jobs in its terminal commit.
        var finished = !outcome.OpensPark && outcome.Row is { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Finished };
        var settlesJobs = (terminated || cancelled || faulted || finished) && rootTimedJobSettlement && previous is { Jobs: not null } &&
            outcome.Row is { Jobs: null, Cascade: null, Children: null } &&
            outcome.FoundationCascade is { Entries.Children.IsEmpty: true, Entries.Jobs.IsEmpty: false, Input: null } && outcome.Sent.Count == 0;
        if (outcome.Row is not { } next ||
            next.Status is not (Elsa.Workflows.Engine.Durable.InstanceStatus.Running or Elsa.Workflows.Engine.Durable.InstanceStatus.Finished) && !timedFault && !terminated && !faulted && !cancelled ||
            !SupportsSends(next) ||
            outcome.Held.Count != 0 || (issueSelf is null && outcome.CancelledRows.Any()) ||
            roots is null && (outcome.Subscribed.Count != 0 || outcome.Unsubscribed.Count != 0) ||
            outcome.Replied.Count != 0 && !SupportsExplicitRootReply(outcome) ||
            // Emitted output is live: the owner releases it to the callers it holds for the root, whichever turn consumed
            // their delivery, and drops it when it holds none (ReplySender.Release), as the in-memory reference does.
            outcome.FoundationCascade is not null && !settlesJobs && !childCascade || outcome.InMemory && !inline)
            throw new NotSupportedException("This provider supports checkpoint, journal and terminal cleanup for ordinary roots.");
        if (outcome.CancelledRows.Any()) outcome.FoundationSelfRecalls = outcome.CancelledRows.ToHashSet();

        static bool IsAuthoredPublication(Elsa.Workflows.Engine.Durable.Message message) => message.FoundationPublish?.Authored is not null;

        static bool IsChildEffect(Elsa.Workflows.Engine.Durable.Message message) =>
            message.BindFoundationChild || message.FoundationRootChildInput || message.CascadeOrigin || message.Kind == Elsa.Workflows.Engine.Durable.Kinds.ChildFinished;

        bool SupportsSends(Elsa.Workflows.Engine.Durable.InstanceRow row)
        {
            if (!rootTimedJobSettlement || issueSelf is null)
                return rootTimedJobSettlement && Elsa.Workflows.Engine.Durable.RootJobTicket.StartsTimedPair(outcome.Sent, row.Id, row.Model) ||
                    outcome.Sent.All(message => SupportedSend(message, row));
            var jobSends = outcome.Sent.Where(Elsa.Workflows.Engine.Durable.RootJobTicket.IsTimedSend).ToArray();
            return (jobSends.Length == 0 || Elsa.Workflows.Engine.Durable.RootJobTicket.StartsTimedJobs(jobSends, row.Id, row.Model, roots is not null)) &&
                outcome.Sent.Where(message => !Elsa.Workflows.Engine.Durable.RootJobTicket.IsTimedSend(message)).All(message => SupportedSend(message, row));
        }

        bool SupportedSend(Elsa.Workflows.Engine.Durable.Message message, Elsa.Workflows.Engine.Durable.InstanceRow row) =>
            rootJobHandle is not null && message.HasIssuedTicket && Elsa.Workflows.Engine.Durable.RootJobTicket.Read(message, row.Id, row.Model) is not null ||
            issueSelf is { } issuer && Elsa.Workflows.Engine.Durable.FoundationSelfSend.IsSelfInput(message, row.Id, row.Creation);
    }

    /// <summary>Whether a cancelling turn's cascade names, in order, the stored registry less the final notices it consumes.</summary>
    internal static bool CascadesResidualChildren(Elsa.Workflows.Engine.Durable.TurnOutcome outcome, Elsa.Workflows.Engine.Durable.InstanceRow? previous, Elsa.Workflows.Engine.Durable.InstanceRow next) =>
        Elsa.Workflows.Engine.Durable.ChildRegistry.Residual(previous?.Children,
                outcome.Consumed.Where(delivery => delivery.Durable).Select(delivery => delivery.Message), next.Id, next.Creation)
            .SequenceEqual(outcome.FoundationCascade?.Entries.Children ?? []);

    private bool CanSettleParkedTimedJob(Elsa.Workflows.Engine.Durable.InstanceRow row, Elsa.Workflows.Engine.Durable.Delivery delivery) =>
        roots is not null && rootTimedJobSettlement && IsRootParked(row) &&
        row is { Creation: 1, FoundationDispatchHeader: not null } &&
        Elsa.Workflows.Engine.Durable.RootJobTicket.IsCompletion(delivery, row, timed: true);

    private Elsa.Workflows.Engine.Durable.TurnOutcome SettleParkedTimedJob(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.InstanceRow row, Elsa.Workflows.Engine.Durable.Delivery delivery)
    {
        var original = delivery.Original!;
        var ticket = original.Read<Elsa.Workflows.Engine.Durable.JobTicket>();
        return new(input.Actor)
        {
            Status = row.Status, Revision = row.Revision, Consumed = [delivery], Cancelled = [Elsa.Workflows.Engine.Durable.InboxKey.Issued(ticket.Timer!)],
            FoundationParkedJob = new(row.Revision,
                new((original with { }).AsEngineTicket(), (delivery.Message with { }).AsEngineTicket(), delivery.CompletedAt))
        };
    }

    private Elsa.Workflows.Engine.Durable.TurnOutcome? SettleRootTimedJob(Elsa.Workflows.Engine.Durable.TurnInput input)
    {
        if (!rootTimedJobSettlement || input.Row is not { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Running, Creation: 1 } row ||
            input.Taken is not [{ Durable: true } item]) return null;
        if (Elsa.Workflows.Engine.Durable.RootJobTicket.IsCompletion(item, row, timed: true))
        {
            var original = item.Original!;
            return SettleJob(input, row, item.Message.Read<Elsa.Workflows.Engine.Durable.JobFinished>(), original.JobGeneration,
                original.Read<Elsa.Workflows.Engine.Durable.JobTicket>().Timer, cancel: false, root: true);
        }
        if (item.Message is { Kind: Elsa.Workflows.Engine.Durable.Kinds.JobDeadline, Due: { } due } deadline &&
            deadline.Read<Elsa.Workflows.Engine.Durable.JobDeadline>() is { Key: var key } && Elsa.Workflows.Engine.Durable.JobRegistry.Generation(row, key) is { } generation &&
            deadline.WithoutTicketAuthority() == Elsa.Workflows.Engine.Durable.RootJobTicket.Deadline(row.Id, key, generation, due))
            return SettleJob(input, row, new Elsa.Workflows.Engine.Durable.JobFinished(key, null, "timeout"), generation, null, cancel: true, root: true);
        return null;
    }
}
