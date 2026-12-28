using Elsa.Actors.Addressing;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;

namespace Elsa.Workflows.Engine.SampleActors;

/// <summary>
/// What a model sees of one turn of a workflow instance. The instance's part (status, definition, children, the
/// parent's notice, the history envelope) is kept here; the durable part (sends, jobs, holds, waits, live output) is
/// layer 2's <see cref="DurableTurn"/>. Nothing leaves it before <see cref="Seal"/>.
/// </summary>
internal sealed class Turn : ITurn
{
    private readonly TurnInput _input;
    private readonly DurableTurn _durable;
    private readonly List<object> _entries = [];
    private readonly List<CreationAddress> _children;
    private InstanceStatus _status = InstanceStatus.Running;
    private object? _output;
    private string? _definition;

    internal Turn(TurnInput input)
    {
        _input = input;
        _durable = new DurableTurn(input);
        var (row, spec) = (input.Row, input.Spec);
        _status = row?.Status ?? InstanceStatus.Running;
        Instance = new InstanceInfo(new InstanceRef(input.Actor), row?.Model ?? spec!.Model, row?.Definition ?? spec!.Definition,
            row is null ? spec!.Parent : row.Parent, input.Creation, row?.ParentCreation ?? spec?.ParentCreation ?? 0);
        _children = ChildRegistry.Read(row?.Children);
        foreach (var message in Inbox)
            if (Instance.Creation == 0 && message.Kind == WorkflowKinds.ChildFinished)
            {
                var finished = message.Read<ChildFinished>();
                _children.Remove(new(finished.Child, finished.Creation));
            }
    }

    public InstanceInfo Instance { get; }
    public long Now => _input.Services.Now;
    public ICommitClock Clock => _durable.Clock;
    public IReadOnlyList<Message> Inbox => _durable.Inbox;
    public object State { get; set; } = null!;
    public object? Ambient => _durable.Ambient;
    private string Id => Instance.Ref.Id;
    private bool Has(Flaw flaw) => _input.Services.Has(flaw);

    public void Emit(string channel, object? item) => _durable.Emit(channel, item);
    public void Reply(Message request, string channel, object? item) => _durable.Reply(request, channel, item);
    public bool Redelivered(Message message) => _durable.Redelivered(message);
    public string Send(InstanceRef target, string kind, object? payload = null, SendOptions? options = null) => _durable.Send(target, kind, payload, options);
    public void Recall(string message) => _durable.Recall(message);

    public InstanceRef Start(StartSpec spec, Placement placement = Placement.WithParent, bool detached = false)
    {
        // With its parent by default, so a call tree talks in memory and commits together; spread, for a wide fan-out.
        if (Instance.Creation == 0 && spec.Creation is not null) throw new NotSupportedException("an unqualified parent cannot pin a qualified child");
        var stem = Instance.Creation > 0 ? CreationProtocol.Origin(Id, Instance.Creation) : Id[(Id.IndexOf('/') + 1)..];
        var name = $"{stem}~{_durable.Revision}.{_durable.Ordinal}";
        var destination = placement == Placement.Spread ? InstanceRef.Spread(name, _input.Services.Partitions) : Instance.Ref.Partition;
        var child = _durable.StartChild(spec with { Parent = detached ? null : Id, ParentCreation = detached ? 0 : Instance.Creation }, destination);
        if (!detached) _children.Add(new(child.Id, Instance.Creation > 0 ? 1 : 0));
        return child;
    }

    public void StartJob(string key, object? arguments = null) => _durable.StartJob(key, arguments);
    public CreationAddress ChildAddress(InstanceRef child) => _children.Single(c => c.Id == child.Id);
    public void CancelJob(string key) => _durable.CancelJob(key);
    public void Hold(Message message) => _durable.Hold(message);
    public void Subscribe(string key, string wait, bool keep = false) => _durable.Subscribe(key, wait, keep);
    public void Unsubscribe(string key, string wait) => _durable.Unsubscribe(key, wait);
    public string Publish(string key, string? payload, TimeSpan keep) => _durable.Publish(key, payload, keep);

    public void Record(object entry)
    {
        if ((_input.Row?.History ?? _input.Spec!.History) == History.Full)
            _entries.Add(System.Text.Json.JsonSerializer.SerializeToElement(entry));
    }
    public void Rebind(string definition) => _definition = Has(Flaw.RebindForgotten) ? null : definition;
    public void SetStatus(InstanceStatus status, string? subStatus = null, object? output = null) => (_status, _output) = (status, output);

    /// <summary>The turn's end is its commit, and the only one.</summary>
    internal TurnOutcome Seal(IExecutionModel model)
    {
        var version=model.StateVersion;
        var created = _input.Row is null;
        var history = _input.Row?.History ?? _input.Spec!.History;
        if (_status != InstanceStatus.Running || Has(Flaw.HoldLoses)) _durable.HoldNothing();     // nothing is held into an ended instance
        var row = new InstanceRow(Id, Instance.Model, _definition ?? Instance.Definition, _status, Json.Write(State), _durable.Revision, Instance.Parent, Jobs: _durable.Jobs(), History: history,
            Children: ChildRegistry.Write(_children), StateVersion: version, Creation: Instance.Creation,
            StartIntent: _input.Row?.StartIntent ?? CreationProtocol.Fingerprint(_input.Spec, _input.Taken[_input.From].Message.Kind, _input.Taken[_input.From].Message.Payload),
            ParentCreation: _input.Row?.ParentCreation ?? _input.Spec?.ParentCreation ?? 0);
        if (_input.Row is { Status: not InstanceStatus.Running } ended)
            row = ended with { State = Json.Write(State), Revision = _durable.Revision, StateVersion = version, Jobs = _durable.Jobs() };
        if (_status != InstanceStatus.Running && _input.Row is not { Status: not InstanceStatus.Running } && row.Parent is not null) _durable.AddTerminalNotice(WorkflowInstance.Finished(row, _output is null ? null : Json.Write(_output)));
        var unit = _durable.Outcome(row.Status);
        // A qualified notice held by the model is still owed after eviction or owner recovery.
        if (Instance.Creation > 0)
        {
            foreach (var delivery in unit.Consumed)
                if (delivery.Message.Kind == WorkflowKinds.ChildFinished)
                {
                    var finished = delivery.Message.Read<ChildFinished>();
                    _children.Remove(new(finished.Child, finished.Creation));
                }
            row = row with { Children = ChildRegistry.Write(_children) };
        }
        // An ephemeral instance that ends in the turn that created it, or while it is still in memory, and leaves nothing
        // for anyone else, is never written.
        var unwritten = created ? Instance.Creation == 0 && _input.Spec!.Ephemeral : _input.Unwritten;
        // The history of its turns in memory comes with the commit that writes it (decision 4).
        List<object> entries = _input.Unwritten && _input.Pending is List<object> pending ? [.. pending, .. _entries] : _entries;
        if (unwritten && (created || _input.CheckpointTime < _input.Until) && _status != InstanceStatus.Running && _durable.SentCount == 0 && _durable.SubscribedCount == 0 && unit.Replied.Count == 0)
        {
            if (!Id.StartsWith($"g{Instance.Ref.Partition}/key/", StringComparison.Ordinal)) return unit;
            // Metadata is a persistence obligation unless its model explicitly supplies a state-free terminal
            // protocol. Both profiles share the existing durable start-consumption commit.
            if (model is not IModelMetadata || model is IStateFreeTerminalMetadata metadata &&
                metadata.CanUseIdentityOnly(State,_status,Clock)) row = row with { State = "null", IdentityOnly = true, IdentityMetadataRequired = model is IStateFreeTerminalMetadata };
        }
        // Decision 4: one that waits only for its own short timers and jobs stays in memory, unwritten, up to its short wait.
        if (unwritten && _status == InstanceStatus.Running)
        {
            var until = created ? _input.Services.Now + (long)(_input.Spec!.ShortWait ?? _input.Services.ShortWait).TotalMilliseconds : _input.Until;
            if (created)
                foreach (var reply in _input.Taken.Select(i => i.Message.ReplyTo).OfType<string>())
                    until = Math.Min(until, ReplyTo.Parse(reply).Deadline);
            if (_durable.CanWaitInMemory(until))
            {
                _durable.WaitInMemory();
                var kept = _durable.Seal(unit, row, State, null);
                (kept.InMemory, kept.Until, kept.Pending) = (true, until, entries);
                return kept;
            }
        }
        unit = _durable.Seal(unit, row, State, WorkflowInstance.Journal(history, entries));
        if (_status != InstanceStatus.Running && _input.Row is not { Status: not InstanceStatus.Running })
            unit.Row = WorkflowCommitClock.End(unit.Row!);
        return unit;
    }
}
