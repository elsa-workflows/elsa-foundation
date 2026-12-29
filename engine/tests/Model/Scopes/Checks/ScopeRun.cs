using System.Text.Json.Nodes;
using Elsa.Actors.Addressing;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using Elsa.Workflows.Engine.Simulation;
using Elsa.Workflows.Engine.Simulation.Native;

namespace Elsa.Workflows.Engine.Model.Scopes.Checks;

/// <summary>One workflow run on two simulated hosts, which a check stops, moves to the other host and reads from its stored state.</summary>
internal sealed class ScopeRun
{
    private readonly World _world = new(new Config(2, 1, Flaw.None, CreateWorkload: NativeWorkload.Create(NativeFlaw.None))) { Auto = true };
    private readonly InstanceRef _target = InstanceRef.In(0, "scopes");
    private int _host, _messages;

    public ScopeRun(string mode, bool nested, Node root, params (string Name, object? Value)[] variables) : this(mode, nested, root, null, variables)
    {
    }

    public ScopeRun(string mode, bool nested, Node root, IncidentStrategy? incidents, params (string Name, object? Value)[] variables)
    {
        if (nested) root = TestWf.Flowchart("outer", [root, Wf.Set("returned", "returned", true)], [new(root.Id, "returned")]);
        NativeWorkflows.Registry.Add(new Workflow("scopes", root, variables.ToDictionary(v => v.Name, v => Values.From(v.Value))) { IncidentStrategy = incidents });
        Apply(new("take", Actor.Id));
        Add(new("start", _target, Kinds.Start, Start: NativeModel.Spec("scopes", mode) with { Creation = new(1, 0, "scopes") }));
    }

    private Actor Actor => _world.Of(_host, 0);

    public NativeState State => Json.Read<NativeState>(_world.Store.Instances[_target.Id].State);

    public InstanceStatus Status => _world.Store.Instances[_target.Id].Status;

    public string? Variable(string name) => State.Variables.GetValueOrDefault(name)?.ToString();

    /// <summary>The variable <paramref name="name"/> in the scopes that <paramref name="owner"/> holds.</summary>
    public string? Local(string owner, string name)
    {
        var state = State;
        var frame = state.Frames.Values.Single(f => f.Node == owner).Id;
        return state.LexicalScopes!.Values.Single(scope => scope.Owner == frame && scope.Values.ContainsKey(name)).Values[name]?.ToString();
    }

    /// <summary>The nodes that hold scopes now, in order.</summary>
    public string Owners()
    {
        var state = State;
        return string.Join(' ', (state.LexicalScopes ?? []).Values.Select(scope => state.Frames.GetValueOrDefault(scope.Owner)?.Node ?? "(an ended step)").Distinct().Order(StringComparer.Ordinal));
    }

    public void Open(string gate) => Send(NativeKinds.Resume, Gate.Open(gate));

    public void Send(string kind, string payload = "")
    {
        Add(new("message-" + ++_messages, _target, kind, payload, TargetCreation: 1));
        Drain();
    }

    /// <summary>Runs until nothing is left to do, or until <paramref name="stop"/> holds for the state just stored.</summary>
    public void Drain(Func<NativeState, bool>? stop = null)
    {
        for (var i = 0; i < 300; i++)
        {
            Apply(new("poll", Actor.Id));
            if (Actor.Worker.NeedsLoad) Apply(new("load", Actor.Id));
            if (Actor.Worker.Ready.Contains(_target.Id)) Apply(new("turn", Actor.Id, S: _target.Id));
            else if (!Actor.Worker.NeedsFlush && !Actor.Worker.NeedsMeet)
            {
                Check(stop is null, "the run ended before the state that the check waits for");
                return;
            }
            if (Actor.Worker.NeedsFlush) Apply(new("flush", Actor.Id));
            if (stop is not null && _world.Store.Instances.ContainsKey(_target.Id) && stop(State)) return;
            if (Actor.Worker.NeedsMeet) Apply(new("meet", Actor.Id));
        }
        throw new InvalidOperationException("The run did not come to rest.");
    }

    /// <summary>Crashes the host; the other one takes the run over from the store.</summary>
    public void Move()
    {
        Apply(new("crash", _host));
        Apply(new("tick", 20_000));
        _host = 1 - _host;
        Apply(new("take", Actor.Id));
        Drain();
    }

    /// <summary>Moves a run at rest, whose scopes must come back as they were stored.</summary>
    public void MoveAtRest()
    {
        var before = Json.Write(State.LexicalScopes);
        Move();
        Check(Json.Write(State.LexicalScopes) == before, "the scopes changed when another host took the run over");
    }

    public void CheckFinished(bool nested)
    {
        Check(Status == InstanceStatus.Finished, "the run did not finish");
        CheckNoScopes();
        if (nested) Check(Variable("returned") == "true", "the enclosing flowchart did not go on");
    }

    public void CheckNoScopes()
    {
        var state = State;
        Check(state.LexicalScopes is null && state.Frames.Values.All(f => f.LexicalScope is null) && state.Agenda.All(w => w.LexicalScope is null),
            "a scope, or a reference to one, outlived its owner");
    }

    public static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private void Add(Message message) => Apply(new("add", M: message));

    private void Apply(Act action)
    {
        _world.Apply(action);
        if (_world.Check() is { } error) throw new InvalidOperationException("Engine: " + error);
    }
}
