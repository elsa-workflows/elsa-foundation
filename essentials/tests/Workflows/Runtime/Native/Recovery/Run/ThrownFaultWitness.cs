using System.Reflection;
using System.Text.Json.Nodes;
using Kernel.Durable;
using Kernel.Native;
using Kernel.Runtime;
using Kernel.Sim;
using Kernel.Sim.Native;
using Kernel.Workflows;

/// <summary>
/// An activity that throws, instead of returning a fault, must stop at a retryable incident as well. A cancellation that
/// the host asked for must not.
/// </summary>
internal static class ThrownFaultWitness
{
    private static readonly string[] s_modes = [Modes.Balanced, Modes.Durable];
    private static readonly string[] s_places = ["root", "sequence", "parallel"];
    private static readonly string[] s_kinds = ["activation", "leaf", "start", "resume", "external"];
    private static readonly string[] s_cuts = ["steady", "lost-before", "lost-answer", "cancel"];
    private static readonly string[] s_boundaries = ["cancel", "nested-cancel", "long-message", "engine"];

    internal static IEnumerable<string> Names =>
        (from mode in s_modes from place in s_places from kind in s_kinds from cut in s_cuts select Name(mode, place, kind, cut))
        .Concat(from mode in s_modes from kind in s_boundaries select BoundaryName(mode, kind));

    internal static void Run()
    {
        foreach (var mode in s_modes)
        {
            foreach (var place in s_places) foreach (var kind in s_kinds) foreach (var cut in s_cuts) Recover(mode, place, kind, cut);
            foreach (var kind in s_boundaries) Boundary(mode, kind);
        }
    }

    private static string Name(string mode, string place, string kind, string cut) => $"recovery:thrown,{mode},place={place},kind={kind},cut={cut}";
    private static string BoundaryName(string mode, string kind) => $"recovery:thrown-boundary,{mode},kind={kind}";

    private static void Recover(string mode, string place, string kind, string cut)
    {
        ThrowingWork.Reset(kind);
        CountedWork.Ran.Clear();
        var run = new ThrownFaultRun();
        var leaf = new Node("leaf", kind == "external" ? typeof(ThrowingExternal) : kind is "start" or "resume" ? typeof(ThrowingWait) : typeof(ThrowingLeaf));
        leaf.Inputs["Value"] = Binding.Literal(17);
        var workflow = Wf.Workflow(ThrownFaultRun.Id, place switch
        {
            "sequence" => TestWf.Sequence("sequence", new("before", typeof(CountedWork)), leaf, new("after", typeof(CountedWork))),
            "parallel" => TestWf.Parallel("parallel", null, leaf, TestWf.Sequence("sibling", new("before", typeof(CountedWork)), TestWf.Event("sibling-wait", "sibling"))),
            _ => leaf
        });
        workflow.InterventionRequested = true;
        NativeWorkflows.Registry.Add(workflow);
        void Resume() { run.Send(NativeKinds.Resume, new ResumeStimulus("release")); run.Drain(); }
        Frame? Leaf() => run.State.Frames.Values.SingleOrDefault(frame => frame.Node == "leaf");

        run.Start(mode);
        if (kind == "resume") Resume();
        Check(Leaf() is { Intervention.Fault: { Code: "exception" } fault } held && held.RecoveryInputs?["Value"]?.ToString() == "17" &&
            fault.Message.Contains("dependency unavailable", StringComparison.Ordinal), "T1: a thrown exception did not become a held incident with its inputs");
        Check(CountedWork.Ran.SequenceEqual(place == "root" ? [] : ["before"]), "T1: a thrown exception repeated or skipped ordinary work");
        if (cut == "cancel")
        {
            var calls = ThrowingWork.Calls.Count;
            run.Send(Kinds.Terminate); run.Drain();
            Check(run.Status == InstanceStatus.Cancelled && ThrowingWork.Calls.Count == calls, "T2: ending the run repeated the failed activity");
        }
        else
        {
            run.Reload();
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                var source = Leaf()!;
                var request = run.Send(NativeRetry.Kind, new NativeRetry("repair-" + attempt, source.Id, source.Intervention!.Id, "dependency repaired"));
                if (attempt == 1 && cut != "steady") run.Cut(request, landed: cut == "lost-answer");
                else run.Drain();
                run.Reload();
                if (kind == "resume") Resume();
                Check(attempt == 2 || Leaf()?.Intervention?.Fault.Code == "exception", "T3: the second exception lost its incident");
            }
            if (place == "parallel") { run.Send(NativeKinds.Resume, new ResumeStimulus("sibling")); run.Drain(); }
            Check(run.Status == InstanceStatus.Finished && ThrowingWork.Calls.Count == Expected(kind) && ThrowingWork.Calls.All(call => call.Value == 17) &&
                ThrowingWork.Calls.Select(call => call.Operation).Distinct().Count() == 1, "T4: the repaired activity ran too often, or lost its inputs or its operation key");
            Check(CountedWork.Ran.SequenceEqual(place switch { "sequence" => ["before", "after"], "parallel" => ["before"], _ => Array.Empty<string>() }),
                "T4: the repair repeated or skipped ordinary work");
        }
        Console.WriteLine("PASS " + Name(mode, place, kind, cut));
    }

    // Two failures and the repair. A property setter fails before the call; a resumed activity starts again each time.
    private static int Expected(string kind) => kind switch { "activation" => 1, "resume" => 6, _ => 3 };

    /// <summary>Runs one turn directly, because the simulation never cancels a turn.</summary>
    private static void Boundary(string mode, string kind)
    {
        var registry = new WorkflowRegistry();
        var workflow = Wf.Workflow("boundary", Wf.Node<ThrowingBoundary>("leaf", ("Kind", Binding.Literal(kind))));
        workflow.InterventionRequested = true;
        registry.Add(workflow);
        var turn = DispatchProxy.Create<ITurn, BoundaryTurn>();
        var fixture = (BoundaryTurn)(object)turn;
        fixture.State = new() { Mode = mode };
        Exception? thrown = null;
        try { new NativeModel(registry).TurnAsync(turn, new(canceled: kind.EndsWith("cancel", StringComparison.Ordinal))).AsTask().GetAwaiter().GetResult(); }
        catch (Exception error) { thrown = error; }
        while (thrown is TargetInvocationException { InnerException: { } inner }) thrown = inner;
        var incident = fixture.State.Frames.Values.SingleOrDefault()?.Intervention;
        if (kind == "long-message") Check(thrown is null && incident is { Fault: { Code: "exception", Message.Length: 2048 } }, "T5: a long message was not cut: " + thrown);
        else if (kind == "engine") Check(thrown is InvalidOperationException { Message: BoundaryTurn.EmitFailure } && incident is null, "T5: a failure of the engine itself was saved as an incident: " + thrown);
        else Check(thrown is OperationCanceledException && incident is null, "T5: a cancelled turn was saved as an incident: " + thrown);
        Console.WriteLine("PASS " + BoundaryName(mode, kind));
    }

    internal static void Check(bool passed, string detail) { if (!passed) throw new InvalidOperationException(detail); }
}

/// <summary>One run on two simulated hosts that take over from each other.</summary>
internal sealed class ThrownFaultRun
{
    internal const string Id = "thrown-fault";
    private readonly World _world = new(new Config(2, 1, Flaw.None, Native: true)) { Auto = true };
    private readonly InstanceRef _target = InstanceRef.In(0, Id);
    private int _owner, _messages;

    private Actor Actor => _world.Of(_owner, 0);
    internal NativeState State => Json.Read<NativeState>(_world.Store.Instances[_target.Id].State);
    internal InstanceStatus Status => _world.Store.Instances[_target.Id].Status;

    internal void Start(string mode)
    {
        Apply(new("take", Actor.Id));
        Apply(new("add", M: new("start", _target, Kinds.Start, Start: NativeModel.Spec(Id, mode) with { Creation = new(1, 0, "thrown-fault-proof") })));
        Drain();
    }

    internal string Send(string kind, object? payload = null)
    {
        var id = "message-" + ++_messages;
        Apply(new("add", M: new(id, _target, kind, payload is null ? null : Json.Write(payload), TargetCreation: 1)));
        return id;
    }

    internal void Drain()
    {
        for (var i = 0; i < 100; i++)
        {
            if (!Turn() && !Actor.Worker.NeedsFlush && !Actor.Worker.NeedsMeet) return;
            Settle();
        }
        throw new InvalidOperationException("T0: the run did not settle");
    }

    internal void Reload()
    {
        Apply(new("crash", _owner)); Apply(new("tick", 20_000)); _owner = 1 - _owner;
        Apply(new("take", Actor.Id)); Drain();
    }

    /// <summary>Loses the commit of this message, or only its answer, and lets the other host take over.</summary>
    internal void Cut(string message, bool landed)
    {
        for (var i = 0; ; i++)
        {
            ThrownFaultWitness.Check(i < 100, "T0: the message was never taken");
            Turn();
            if (Actor.Worker.Queued > 0 && Actor.Worker.Messages.Any(m => m.Id == message && m.Taken)) break;
            Settle();
        }
        _world.Auto = false;
        var (actor, call) = (Actor, Actor.Calls.Count);
        Apply(new("flush", actor.Id));
        ThrownFaultWitness.Check(actor.Calls.Count == call + 1 && actor.Calls[call].Kind == "commit", "T0: the turn made no commit");
        Apply(new(landed ? "exec" : "lose", actor.Id, call));
        Apply(new("answer", actor.Id, call, Flag: true));
        _world.Auto = true;
        Reload();
    }

    private bool Turn()
    {
        Apply(new("poll", Actor.Id));
        if (Actor.Worker.NeedsLoad) Apply(new("load", Actor.Id));
        if (!Actor.Worker.Ready.Contains(_target.Id)) return false;
        Apply(new("turn", Actor.Id, S: _target.Id));
        return true;
    }

    private void Settle()
    {
        if (Actor.Worker.NeedsFlush) Apply(new("flush", Actor.Id));
        if (Actor.Worker.NeedsMeet) Apply(new("meet", Actor.Id));
    }

    private void Apply(Act action)
    {
        _world.Apply(action);
        if (_world.Check() is { } error) throw new InvalidOperationException("Kernel: " + error);
    }
}

/// <summary>Fails the first two times at one phase, then works.</summary>
internal static class ThrowingWork
{
    private static string s_phase = "";
    private static int s_failures;
    internal static readonly List<(string Operation, int Value)> Calls = [];

    internal static void Reset(string phase) { s_phase = phase; s_failures = 0; Calls.Clear(); }
    internal static void Do(ActivityContext context, int value, string phase) { Calls.Add((context.OperationKey, value)); Fail(phase); }
    internal static void Fail(string phase)
    {
        if (s_phase == phase && s_failures++ < 2) throw new InvalidOperationException("dependency unavailable");
    }
    internal static bool Waits => s_phase == "resume";
}

internal sealed class ThrowingLeaf : Kernel.Native.Activity<int>
{
    private int _value;
    public ThrowingLeaf() { }
    [Input] public int Value { get => _value; set { ThrowingWork.Fail("activation"); _value = value; } }
    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) { ThrowingWork.Do(context, Value, "leaf"); return new(Complete(Value)); }
}

[External]
internal sealed class ThrowingExternal : Kernel.Native.Activity<int>
{
    public ThrowingExternal() { }
    [Input] public int Value { get; set; }
    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) { ThrowingWork.Do(context, Value, "external"); return new(Complete(Value)); }
}

internal sealed class ThrowingWait : StatefulActivity<int, int, JsonNode?>
{
    public ThrowingWait() { }
    [Input] public int Value { get; set; }
    protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context)
    {
        ThrowingWork.Do(context, Value, "start");
        return new(ThrowingWork.Waits ? Suspend(Value, TestWf.EventWait("release")) : Complete(Value));
    }
    protected override ValueTask<Transition> ResumeAsync(ResumeContext<int, JsonNode?> context) { ThrowingWork.Do(context, context.State, "resume"); return new(Complete(context.State)); }
}

/// <summary>Ordinary work around the failing activity.</summary>
internal sealed class CountedWork : Kernel.Native.Activity
{
    internal static readonly List<string> Ran = [];
    public CountedWork() { }
    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) { Ran.Add(context.NodeId); return new(Complete()); }
}

internal sealed class ThrowingBoundary : Kernel.Native.Activity
{
    private string _kind = "";
    public ThrowingBoundary() { }
    [Input] public string Kind
    {
        get => _kind;
        set { if (value == "nested-cancel") throw new TargetInvocationException(new OperationCanceledException()); _kind = value; }
    }
    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) => Kind switch
    {
        "engine" => new(Complete().With(PrototypeEffects.Emit("response", null))),
        "cancel" => throw new OperationCanceledException(context.CancellationToken),
        _ => throw new InvalidOperationException(new string('x', 4096))
    };
}

/// <summary>The few members of a turn that a start without a store needs. DispatchProxy requires a public class.</summary>
public class BoundaryTurn : DispatchProxy
{
    private static readonly InstanceRef s_target = InstanceRef.In(0, "boundary");
    internal const string EmitFailure = "the store refused the response";
    internal NativeState State = new();
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case "get_State": return State;
            case "set_State": State = (NativeState)args![0]!; return null;
            case "get_Instance": return new InstanceInfo(s_target, "native", "boundary", null, 1);
            case "get_Inbox": return new Message[] { new("start", s_target, Kinds.Start, Start: NativeModel.Spec("boundary", State.Mode)) };
            case "get_Now": return 0L;
            case "get_Ambient" or "Record": return null;
            case "Emit": throw new InvalidOperationException(EmitFailure);
            default: throw new InvalidOperationException("Unexpected call: " + method.Name);
        }
    }
}
