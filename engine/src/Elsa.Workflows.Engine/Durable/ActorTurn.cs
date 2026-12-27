using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Partitions;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;
using Durable = Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Durable;

internal sealed partial class ActorAdapter
{
    private sealed class ContributingTurn(ActorAdapter owner, Durable.TurnInput input, ActorCore.ActorHeader header, object? ambient)
        : ActorTurn(owner, input, header, ambient), ActorCore.IActorContributionSink
    {
        private readonly Lock _gate = new();

        // Null during the synchronous part of TurnAsync. Observe the original operation because a
        // source can already be complete while its continuation (including an AsTask proxy) is queued.
        private ValueTaskAwaiter? _invocation;

        public async ValueTask InvokeAsync(ActorCore.IActorType actor)
        {
            ValueTaskAwaiter operation;
            try
            {
                operation = actor.TurnAsync(this, CancellationToken.None).GetAwaiter();
                lock (_gate) _invocation = operation;
                if (!operation.IsCompleted)
                {
                    // A source may run the callback under its own lock while Add is reading its status.
                    // Signal only. Never acquire the sink lock on that callback's stack.
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    operation.UnsafeOnCompleted(ready.SetResult);
                    await ready.Task.ConfigureAwait(false);
                }
            }
            finally
            {
                // GetResult may release a pooled source for reuse. Stop consulting it before consuming it.
                lock (_gate) _invocation = ValueTask.CompletedTask.GetAwaiter();
            }
            operation.GetResult();
        }

        public void Add<T>(T data) where T : notnull
        {
            lock (_gate)
            {
                if (_invocation is { IsCompleted: true }) throw new InvalidOperationException("The actor turn has ended.");
                ArgumentNullException.ThrowIfNull(data);
                if (typeof(T) != typeof(Contract.ActorValueRecord) || data is not Contract.ActorValueRecord value)
                    throw new InvalidOperationException("This actor did not declare that contribution type.");
                StageValue(value);
            }
        }
    }

    private class ActorTurn : ActorCore.IActorTurn, Contract.IRetainedRootResponseTurn
    {
        private readonly Elsa.Workflows.Engine.Durable.InMemoryStore? _inMemory;
        private readonly IRootDispatchHeaders? _roots;
        private readonly Elsa.Workflows.Engine.Durable.FoundationSelfIssuer? _issueSelf;
        private readonly Func<string, string>? _rootJobHandle;
        private readonly bool _rootTimedJobs;
        private readonly int _terminalOutputLimit;
        private readonly string? _primaryChildType;
        private TurnContributions.Builder? _contributions;
        private Elsa.Workflows.Engine.Durable.InMemoryStore Store => _inMemory ?? throw new NotSupportedException("The ordinary-root provider does not implement this authored effect.");
        private readonly Elsa.Workflows.Engine.Durable.TurnInput _input;
        private readonly Elsa.Workflows.Engine.Durable.DurableTurn _turn;
        private readonly List<Elsa.Workflows.Engine.Durable.CreationAddress> _children;
        private readonly Dictionary<ActorCore.ActorRef, Elsa.Workflows.Engine.Durable.CreationAddress> _stagedChildren = [];
        private readonly Dictionary<ActorCore.Message, Elsa.Workflows.Engine.Durable.Message> _messages = new(ReferenceEqualityComparer.Instance);
        private readonly List<object> _entries = [];
        private readonly HashSet<Elsa.Workflows.Engine.Durable.InboxKey> _repliedAfterEmit = [];
        private readonly Elsa.Workflows.Engine.Durable.InstanceRow _row;
        private Elsa.Workflows.Engine.Durable.FoundationHeaderChange? _header;
        private ActorCore.ActorStatus _status;
        private object? _output;
        private object? _recordedOutput;
        private string? _childNoticeMetadata;
        private RetainedRootResponse? _retainedResponse;
        private bool _emitted;
        private bool _migrated;

        public ActorTurn(ActorAdapter owner, Durable.TurnInput input, ActorCore.ActorHeader header, object? ambient)
        {
            _inMemory = owner.inMemory;
            _roots = owner.roots;
            _issueSelf = owner.issueSelf;
            _rootJobHandle = owner.rootJobHandle;
            _rootTimedJobs = owner.rootTimedJobSettlement;
            _terminalOutputLimit = owner.rootTerminalOutputLimit;
            _primaryChildType = owner.auxiliaryActor is null ? null : owner.actor.Type;
            _input = input;
            Now = input.Services.Now;
            _turn = new(input, foundation: true);
            Header = header;
            Ambient = ambient;
            _row = input.Row ?? NewRow(input.Actor, input.Spec!, input.Taken[input.From].Message);
            State = _row.FoundationNullState ? null : _row.State;
            Memory = input.Memory;
            _status = header.Status;
            _children = Elsa.Workflows.Engine.Durable.ChildRegistry.Read(_row.Children);
            var inbox = new List<ActorCore.Message>();
            foreach (var entry in _turn.Inbox)
            {
                var message = Project(entry);
                _messages.Add(message, entry);
                inbox.Add(message);
            }
            Inbox = inbox.AsReadOnly();
        }

        public ActorCore.ActorHeader Header { get; }
        public ActorCore.ActorStartSettings? StartSettings => _input.Spec is { } start
            ? new(start.Ephemeral, (ActorCore.History)start.History)
            : null;
        public long Now { get; }
        public IReadOnlyList<ActorCore.Message> Inbox { get; }
        public string? State { get; set; }
        public object? Memory { get; set; }
        public object? Ambient { get; }

        void Contract.IRetainedRootResponseTurn.RetainFirstResponse(string key, string? payload)
        {
            if (_roots is null || _row is not { Parent: null, FoundationInlineBirth: null })
                throw new NotSupportedException("Retained responses require a persisted root.");
            if (key is not { Length: 64 } || !key.All(char.IsAsciiHexDigitLower))
                throw new ArgumentException("A retained response key must be a canonical SHA-256 digest.", nameof(key));
            if (_retainedResponse is not null) return;
            var present = payload is not null;
            var bytes = present && FoundationMetadataLimits.FitsContent(payload) ? Encoding.UTF8.GetBytes(payload!) : null;
            _retainedResponse = new(key, Now, present, bytes);
        }

        public void Emit(string channel, object? item)
        {
            _emitted = true;
            _turn.Emit(channel, item);
        }

        public void Reply(ActorCore.Message message, string channel, object? item)
        {
            var request = Received(message);
            _turn.Reply(request, channel, item);
            if (_emitted) _repliedAfterEmit.Add(request.InboxKey);
        }
        public void Hold(ActorCore.Message message) => _turn.Hold(Received(message));

        public string Send(ActorCore.ActorRef target, string kind, string? payload = null, long? dueAt = null)
        {
            HeaderLimits.RequireKind(kind, nameof(kind));
            HeaderLimits.RequireContent(payload, nameof(payload));
            var address = target == Header.Ref ? new Elsa.Workflows.Engine.Durable.CreationAddress(_row.Id, _row.Creation)
                : _stagedChildren.GetValueOrDefault(target) ?? KnownTarget(target) ??
                  throw new ArgumentException("The actor reference was not found.", nameof(target));
            if (kind is ActorCore.Kinds.Start or ActorCore.Kinds.Event or ActorCore.Kinds.ChildFinished or ActorCore.Kinds.JobFinished)
                throw new ArgumentException("The foundation issues this message kind.", nameof(kind));
            if (_issueSelf is not null && target == Header.Ref)
                return _turn.SendToSelf(_issueSelf.Handle, kind, payload, dueAt, recordOrdinal: true);
            if (target != Header.Ref && _roots?.ChildMessageHandle is { } issue)
            {
                if (!_children.Contains(address) || dueAt is not null ||
                    !(Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.IsOrdinaryKind(kind) || kind == ActorCore.Kinds.Terminate && payload is null))
                    throw new NotSupportedException("A root sends only immediate ordinary inputs or Terminate to an attached child.");
                return _turn.SendFromActor(issue, new(address.Id), address.Creation, kind, payload, dueAt, rootChild: true);
            }
            return _turn.SendFromActor(Store, new(address.Id), address.Creation, kind, payload, dueAt);
        }

        private Elsa.Workflows.Engine.Durable.CreationAddress? KnownTarget(ActorCore.ActorRef target) =>
            _roots?.SupportsChildren == true
                ? _children.FirstOrDefault(child => _roots.ChildReference(Header.Tenant, child) == target.Id)
                : Store.FoundationTarget(Header.Tenant, target.Id);

        public void Recall(string id)
        {
            if (id.Length != 65 || id[0] != '~' || id.AsSpan(1).IndexOfAnyExcept("0123456789ABCDEF") >= 0)
                throw new ArgumentException("Recall requires an issued message id.", nameof(id));
            if (_issueSelf is not null) _turn.RecallSelfInput(id);
            else _turn.RecallFromActor(Store, id);
        }

        public ActorCore.ActorRef Start(ActorCore.StartSpec spec, ActorCore.Placement placement = ActorCore.Placement.WithParent, bool detached = false)
        {
            HeaderLimits.ValidateStart(spec.Type, spec.TypeData, spec.Input);
            if (_primaryChildType is { } primary && (Header.Type != primary || spec.Type != primary))
                throw new NotSupportedException("Only the primary root type can start children of its own type on this owner.");
            if (_roots?.SupportsChildren == true && placement != ActorCore.Placement.WithParent)
                throw new NotSupportedException("The store places children in their parent's partition.");
            var destination = placement == ActorCore.Placement.Spread
                ? InstanceRef.Spread(FormattableString.Invariant($"{Header.Ref.Id}/{_turn.Revision}/{_turn.Ordinal}"), _input.Services.Partitions)
                : _turn.Actor.Partition;
            var creator = new Elsa.Workflows.Engine.Durable.StartSpec(spec.Type, spec.TypeData, spec.Input, detached ? null : _row.Id, spec.Ephemeral,
                (Elsa.Workflows.Engine.Durable.History)spec.History, ParentCreation: detached ? 0 : _row.Creation, Labels: StartLabels.Encode(spec.Labels));
            var child = new Elsa.Workflows.Engine.Durable.CreationAddress(_turn.StartFoundationChild(creator, destination).Id, 1);
            var reference = new ActorCore.ActorRef(_roots?.ChildReference(Header.Tenant, child) ??
                Store.ReferenceFor(Header.Tenant, child));
            _stagedChildren.Add(reference, child);
            if (!detached) _children.Add(child);
            return reference;
        }

        public void StartJob(string key, string? arguments = null, TimeSpan? timeout = null, string? pool = null)
        {
            HeaderLimits.RequireName(key, nameof(key), preservesCodeUnits: true);
            if (_rootJobHandle is not null && timeout is not null && !_rootTimedJobs)
                throw new NotSupportedException("This store supports only untimed jobs.");
            ArgumentOutOfRangeException.ThrowIfLessThan(timeout ?? TimeSpan.Zero, TimeSpan.Zero, nameof(timeout));
            long? deadline = timeout is { } period ? checked(Now + (long)period.TotalMilliseconds) : null;
            try { _turn.StartJobWithPayload(key, arguments, deadline, pool, boundMessage: true); }
            catch (Elsa.Workflows.Engine.Durable.MetadataLimitExceeded error)
            {
                throw new ActorCore.MetadataLimitExceeded(error.ParamName, error.LimitBytes);
            }
        }

        public void CancelJob(string key)
        {
            if (_turn.JobGeneration(key) is not { } generation) return;
            if (_inMemory is null)
            {
                // A root provider: a job this turn started goes with its ticket and deadline, which were never sent. An earlier
                // one stays registered: the root's end settles it in its terminal commit, or its result lands where nothing
                // waits for it any more.
                if (_turn.StartedThisTurn(key)) _turn.CancelJob(key, null, null);
                return;
            }
            var ticketKey = Elsa.Workflows.Engine.Durable.InboxKey.Ticket(_row.Id, key, _row.Creation, generation);
            var ticket = Store.FoundationJob(_row.Id, _row.Creation, key, generation).Ticket;
            if (ticket is null && _input.VolatileMessage(ticketKey) is { Kind: Elsa.Workflows.Engine.Durable.Kinds.Job } local)
                ticket = local.Read<Elsa.Workflows.Engine.Durable.JobTicket>();

            var pending = ticket is null ? (Elsa.Workflows.Engine.Durable.InboxKey?)null : ticketKey;
            if (Store.HasFoundationJobResult(_row.Id, _row.Creation, key, generation))
                pending = Elsa.Workflows.Engine.Durable.InboxKey.JobResult(_row.Id, key, _row.Creation, generation);

            var deadline = ticket?.Timer;
            if (deadline is not null && !Store.HasStoredJobDeadline(_row.Id, _row.Creation, deadline) &&
                _input.VolatileMessage(Elsa.Workflows.Engine.Durable.InboxKey.Issued(deadline)) is not { Kind: Elsa.Workflows.Engine.Durable.Kinds.JobDeadline })
                deadline = null;

            _turn.CancelJob(key, pending, deadline);
        }

        public void Subscribe(string key, string wait, bool keep = false)
        {
            HeaderLimits.RequireName(key, nameof(key));
            HeaderLimits.RequireName(wait, nameof(wait));
            RequireLiveWait(key, wait);
            _turn.Subscribe(Qualify(key), wait, keep, Header.Tenant);
        }

        public void Unsubscribe(string key, string wait)
        {
            RequireLiveWait(key, wait);
            _turn.Unsubscribe(Qualify(key), wait, Header.Tenant);
        }

        private void RequireLiveWait(string key, string wait)
        {
            if (_roots is null) return;
            if (!Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsLiveWaitName(key) || !Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsLiveWaitName(wait))
                throw new ArgumentException("The live event key and wait name must fit the relational text encoding.");
        }

        public string Publish(string key, string? payload, TimeSpan keepFor)
        {
            HeaderLimits.RequireName(key, nameof(key));
            HeaderLimits.RequireContent(payload, nameof(payload), Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.EventContentBytes);
            if (_roots is not null && _issueSelf is { } issuer)
            {
                if (!Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsLiveWaitName(key))
                    throw new ArgumentException("The event key must fit the relational text encoding.", nameof(key));
                return _turn.Publish(Qualify(key), payload, keepFor, issuer.Handle, Header.Tenant);
            }
            return _turn.Publish(Qualify(key), payload, keepFor, Store.MessageHandle, Header.Tenant);
        }

        public void Record(object entry)
        {
            if (entry is ActorCore.ActorLifecycle.Migrated && Inbox is [{ Kind: ActorCore.Kinds.Migrate }])
            {
                _migrated = true;
                return;
            }
            if (_row.History == Elsa.Workflows.Engine.Durable.History.Full) _entries.Add(System.Text.Json.JsonSerializer.SerializeToElement(entry));
        }

        public void End(ActorCore.ActorStatus status, object? output = null)
        {
            if (_status != ActorCore.ActorStatus.Running || status is not (ActorCore.ActorStatus.Finished or ActorCore.ActorStatus.Faulted or ActorCore.ActorStatus.Cancelled))
                throw new InvalidOperationException("Only a running actor can end, once, with a final status.");
            (_status, _output) = (status, output);
        }

        public void EndWithChildNotice(ActorCore.ActorStatus status, object? output, string noticeMetadata)
        {
            Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.RequireContent(noticeMetadata, nameof(noticeMetadata), limit: 4096);
            End(status, output);
            _childNoticeMetadata = noticeMetadata;
        }

        public void RecordOutput(object output) => _recordedOutput = output;

        internal void EnsureTerminated()
        {
            if (_row.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running && _status != ActorCore.ActorStatus.Cancelled)
            {
                (_status, _output) = (ActorCore.ActorStatus.Cancelled, null);
                _childNoticeMetadata = null;
            }
        }

        public void SetHeader(string typeData, IReadOnlyDictionary<string, string> labels)
        {
            HeaderLimits.ValidateTypeData(typeData);
            if (labels.Count > HeaderLimits.MaxLabels || labels.Any(pair =>
                Encoding.UTF8.GetByteCount(pair.Key) > HeaderLimits.MaxLabelBytes || Encoding.UTF8.GetByteCount(pair.Value) > HeaderLimits.MaxLabelBytes))
                throw new ArgumentException($"An actor may project {HeaderLimits.MaxLabels} labels of at most 1,024 bytes per key and value.", nameof(labels));
            _header = new(typeData, labels.ToFrozenDictionary(StringComparer.Ordinal));
        }

        protected void StageValue(Contract.ActorValueRecord value)
        {
            if (_roots is null)
                throw new NotSupportedException("Recording values requires a retained actor.");

            (_contributions ??= new()).Add(value.Payload is null ? value : value with { Payload = [.. value.Payload] });
        }

        public Elsa.Workflows.Engine.Durable.TurnOutcome Seal()
        {
            var wasRunning = _row.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running;
            var ended = wasRunning && _status != ActorCore.ActorStatus.Running;
            // A Cancelled run never starts a child it would have waited for: one this turn started goes with its unsent start, as
            // a job does (#6923). A detached child is a run of its own and starts.
            if (ended && _status == ActorCore.ActorStatus.Cancelled)
                foreach (var child in _stagedChildren.Values.Where(_children.Remove)) _turn.WithdrawChild(child);
            var outcome = _turn.Outcome((Elsa.Workflows.Engine.Durable.InstanceStatus)_status);
            outcome.Memory = new(Memory);
            outcome.FoundationRetainedResponse = _retainedResponse;
            var cascades = outcome.Consumed.Any(delivery => delivery.Message.Kind == ActorCore.Kinds.Terminate) ||
                ended && _status == ActorCore.ActorStatus.Cancelled;
            // A root provider settles the jobs still registered at the model's own end (Finished or Faulted; a cancelled job
            // stays registered until then) in a cascade of those jobs alone, which its terminal commit discharges. Its
            // children are untouched, as at an end with no job.
            var settlesJobs = !cascades && ended && _inMemory is null && _turn.Jobs() is not null;

            outcome.Replied.RemoveAll(reply => _repliedAfterEmit.Contains(reply.Message));
            for (var i = 0; i < outcome.Replied.Count; i++)
                outcome.Replied[i] = outcome.Replied[i] with { FromFoundation = true };
            foreach (var notice in outcome.Consumed.Where(entry => entry.Message.Kind == ActorCore.Kinds.ChildFinished))
            {
                var message = notice.Message;
                if (message.Read<Elsa.Workflows.Engine.Durable.FoundationChildNotice>().Final) _children.Remove(new(message.Sender!, message.SenderCreation));
            }

            var cascade = cascades ? new Elsa.Workflows.Engine.Durable.CascadeRegistry(_turn.MoveJobsToCascade(), [.. _children])
                : settlesJobs ? new Elsa.Workflows.Engine.Durable.CascadeRegistry(_turn.MoveJobsToCascade(), []) : null;
            var row = _row.WithFoundationState(State) with { Revision = _turn.Revision, Status = (Elsa.Workflows.Engine.Durable.InstanceStatus)_status, Jobs = _turn.Jobs(),
                Children = cascades ? null : Elsa.Workflows.Engine.Durable.ChildRegistry.Write(_children) };
            outcome.Contributions = _contributions?.Seal(row);
            if (ended)
            {
                if (row.Parent is not null)
                    _turn.AddTerminalNotice(Elsa.Workflows.Engine.Durable.FoundationChildNotice.Create(row,
                        _output is null ? null : Elsa.Workflows.Engine.Durable.Json.Write(_output), final: true, noticeMetadata: _childNoticeMetadata));
                outcome.Unsubscribe = true;
                if (_terminalOutputLimit > 0 && _status == ActorCore.ActorStatus.Finished && _output is JsonObject outputs)
                    outcome.FoundationTerminalOutput = TerminalOutputEncoding.Capture(outputs, _terminalOutputLimit, _recordedOutput as JsonObject);
            }
            if (_input.Row is null) _entries.Insert(0, "start");
            if (ended) _entries.Add("end");
            if (_migrated && outcome.Consumed.Any(delivery => delivery.Message.Kind == ActorCore.Kinds.Migrate)) _entries.Add("migrate");
            var entries = _input.Pending is List<object> pending ? [.. pending, .. _entries] : _entries;
            var journal = entries.Count > 0 ? Elsa.Workflows.Engine.Durable.Json.Write(entries) :
                _row.History == Elsa.Workflows.Engine.Durable.History.State && State != (_row.FoundationNullState ? null : _row.State) ? "[]" : null;
            outcome.Header = _header ?? _row.FoundationInlineHeader ?? (_input.Row is null ? InitialHeader(Header.TypeData, _input.Spec?.Labels) : null);
            if (row.FoundationInlineBirth is not null)
            {
                var until = _input.Unwritten ? _input.Until : InlineUntil();
                var completesWriteFree = outcome.Contributions is null && ended && _input.Spec?.RequiresInlineCommit != true && _roots?.AllowsWriteFreeInlineCompletion(Header.Tenant) != false &&
                    cascade is null or { Count: 0 } && (_input.Row is null || _input.CheckpointTime < until) &&
                    _turn.SentCount == 0 && _turn.SubscribedCount == 0 &&
                    outcome.Held.Count == 0 && outcome.Consumed.TrueForAll(item => !item.Durable);
                if (completesWriteFree)
                {
                    if (_status != ActorCore.ActorStatus.Faulted) return outcome;
                    outcome.SavesOnlyFault = true;
                }

                // A start that must commit with its first turn is durable work: it never waits in memory. A turn of
                // such a start that did not end is sealed. The store commits it with its timer when it waits on one
                // timer of its own, and refuses it otherwise, so durable admission takes it.
                if (outcome.Contributions is null && !ended && _input.Spec?.RequiresInlineCommit != true && outcome.Held.Count == 0 && _turn.CanWaitInMemory(until) &&
                    (_roots?.SupportsInlineStarts != true || _turn.CanKeepInlineMailbox()))
                {
                    _turn.WaitInMemory();
                    outcome.InMemory = true;
                    outcome.Until = until;
                    outcome.Pending = entries;
                    return _turn.Seal(outcome, row with { FoundationInlineHeader = outcome.Header }, State, null);
                }
            }
            var sealedTurn = _turn.Seal(outcome, row, State, journal);
            if (cascade is null) return sealedTurn;
            var opened = Elsa.Workflows.Engine.Durable.CascadeProtocol.Open(sealedTurn, cascade);
            // Opening a cascade clears the row's registries; a jobs-only one leaves its children where they were.
            if (settlesJobs && opened.Row is { } settled) opened.Row = settled with { Children = row.Children };
            return opened;
        }

        private long InlineUntil()
        {
            var configured = checked(Now + (long)_input.Services.ShortWait.TotalMilliseconds);
            return _input.Taken[_input.From].Message.ReplyTo is { } reply
                ? Math.Min(configured, Elsa.Workflows.Engine.Durable.ReplyTo.Parse(reply).Deadline)
                : configured;
        }

        private Elsa.Workflows.Engine.Durable.Message Received(ActorCore.Message message) =>
            _messages.TryGetValue(message, out var received) ? received :
                throw new ArgumentException("The message was not received in this turn.", nameof(message));

        private string Qualify(string key) => Header.Tenant + "_" + key;

        private string? SenderReference(string sender, long creation) =>
            _roots is null ? Store.FoundationReferenceOf(Header.Tenant, sender, creation) :
                _roots.ChildReference(Header.Tenant, new(sender, creation));

        private ActorCore.Message Project(Elsa.Workflows.Engine.Durable.Message message)
        {
            if (_roots is not null && _issueSelf is { } issuer &&
                Elsa.Workflows.Engine.Durable.FoundationInlineRetry.Matches(issuer, _row, message))
                return new(message.Id, ActorCore.Kinds.Start, message.Payload);
            var sender = message.Sender == _row.Id && message.SenderCreation == _row.Creation ? Header.Ref
                : message.Sender is { } source && SenderReference(source, message.SenderCreation) is { } reference
                    ? new ActorCore.ActorRef(reference) : (ActorCore.ActorRef?)null;
            var logicalId = message.Kind == ActorCore.Kinds.JobFinished && !message.FoundationJobResult ? message.Id + "/result" : message.Id;
            var id = _roots?.SupportsChildren == true && (message.BindFoundationChild || message.FoundationRootChildNotice)
                ? "~" + Elsa.Workflows.Engine.Durable.FoundationRootCreator.OperationDigest(message.Id)
                : (message.InboxKey.HasIssuedOrigin || message.InboxScope == Elsa.Workflows.Engine.Durable.InboxKey.EventCreatorScope) && message.StorageId is null
                ? message.Kind == ActorCore.Kinds.JobFinished && _rootJobHandle is { } handle
                    ? handle("inbox:" + logicalId) : Store.MessageHandle("inbox:" + logicalId)
                : message.Id;
            if (message.Start is null && Elsa.Workflows.Engine.Durable.EventRouting.MatchFor(message) is { } match)
            {
                if (!match.Key.StartsWith(Qualify(""), StringComparison.Ordinal))
                    throw new InvalidOperationException("An event from another scope reached this turn.");
                var key = match.Key[(Header.Tenant.Length + 1)..];
                var delivery = new ActorCore.EventDelivered(key, match.Event, match.Wait);
                return new(match.Event, ActorCore.Kinds.Event, message.Payload, Event: delivery);
            }
            if (message.Kind == ActorCore.Kinds.ChildFinished)
            {
                var result = message.Read<Elsa.Workflows.Engine.Durable.FoundationChildNotice>();
                var payload = Elsa.Workflows.Engine.Durable.Json.Write(new ActorCore.ChildFinished(sender!.Value, (ActorCore.ActorStatus)result.Status, result.Output, result.Final)
                {
                    NoticeMetadata = result.NoticeMetadata
                });
                return new(id, message.Kind, payload, sender);
            }
            return new(id, message.Start is null ? message.Kind : ActorCore.Kinds.Start, message.Start?.Input ?? message.Payload, sender);
        }
    }
}
