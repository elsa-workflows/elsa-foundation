using System.Text.Json.Nodes;
using Kernel.Durable;
using Kernel.Native;
using Kernel.Runtime;
using Kernel.Sim;
using Kernel.Sim.Native;

/// <summary>A run that starts without intervention keeps the ordinary fault routing, also when the workflow asks for intervention later.</summary>
internal static class DisabledWitness
{
    private static IEnumerable<(string Mode, bool Stateful)> Cases =>
        from mode in new[] { Modes.Balanced, Modes.Durable } from stateful in new[] { false, true } select (mode, stateful);
    internal static IEnumerable<string> Names => Cases.Select(c => $"recovery:disabled,{c.Mode},stateful={c.Stateful}");
    internal static void Run()
    {
        foreach (var (mode, stateful) in Cases)
        {
            Run(mode, stateful);
            Console.WriteLine($"PASS recovery:disabled,{mode},stateful={stateful}");
        }
    }

    private static void Run(string mode, bool stateful)
    {
        RootLeaf.Calls.Clear();
        StatefulProbe.Calls.Clear(); StatefulProbe.StartFault = false; StatefulProbe.Faults = 1;
        var world = new World(new Config(2, 1, Flaw.None, Native: true)) { Auto = true }; var target = InstanceRef.In(0, "disabled"); var owner = 0;
        Actor Actor() => world.Of(owner, 0);
        var work = stateful
            ? TestWf.Parallel("parent", null,
                Wf.Node<StatefulProbe>("leaf", ("Value", Binding.Var("value")), ("Data", Binding.Literal(new JsonObject { ["kept"] = 9 }))),
                TestWf.Sequence("sibling", TestWf.Event("change", "change"), Wf.Set("changed", "value", -1)))
            : TestWf.Sequence("work", Wf.Node<RootLeaf>("leaf", ("Value", Binding.Literal(7)), ("Index", Binding.Literal(0))));
        var workflow = Wf.Workflow("disabled", Wf.Node<AbsorbRecoveryFault>("outer").With(
            TestWf.Sequence("serial", TestWf.Event("gate", "start"), work)), ("value", 17));
        NativeWorkflows.Registry.Add(workflow);
        void Apply(Act a) { world.Apply(a); if (world.Check() is { } error) throw new InvalidOperationException("Kernel: " + error); }
        void Drain()
        {
            for (var i = 0; i < 100; i++)
            {
                var actor = Actor(); Apply(new("poll", actor.Id)); if (actor.Worker.NeedsLoad) Apply(new("load", actor.Id));
                if (actor.Worker.Ready.Contains(target.Id)) Apply(new("turn", actor.Id, S: target.Id));
                else if (!actor.Worker.NeedsFlush && !actor.Worker.NeedsMeet) return;
                if (actor.Worker.NeedsFlush) Apply(new("flush", actor.Id)); if (actor.Worker.NeedsMeet) Apply(new("meet", actor.Id));
            }
            throw new InvalidOperationException("R0: disabled witness exceeded bounded drain");
        }
        void Release(string name)
        {
            var wait = world.Store.Subscriptions.Single(s => s.Instance == target.Id && s.Key == "event:" + name);
            var release = Events.Route(new(wait.Key, name, Json.Write("payload"), world.Time + 120_000), wait);
            var accepted = world.Store.AddEventAsync(release).Result;
            if (!accepted.Added || accepted.Target != target) throw new InvalidOperationException("The release missed the registered creation.");
            world.Oracle.Note(release.Message);
            if (world.Check() is { } error) throw new InvalidOperationException("Kernel: " + error);
            Drain();
        }
        NativeState State() => Json.Read<NativeState>(world.Store.Instances[target.Id].State);
        Apply(new("take", Actor().Id)); Apply(new("add", M: new("start", target, Kinds.Start, Start: NativeModel.Spec(workflow.Id, mode) with { Creation = new(1, 0, "disabled-proof") }))); Drain();
        workflow.InterventionRequested = true;
        Apply(new("crash", owner)); Apply(new("tick", 20_000)); owner = 1; Apply(new("take", Actor().Id)); Drain();
        Release("start");
        if (stateful)
        {
            if (State().Frames.Values.Single(f => f.Node == "leaf").RecoveryInputs is not null)
                throw new InvalidOperationException("R39: a run that started without intervention saved the inputs of a stateful activity");
            Release("change"); Release("go");
        }
        var state = State();
        if (state.InterventionEnabled || world.Store.Instances[target.Id].Status != InstanceStatus.Finished || state.Frames.Count != 0 ||
            (stateful ? StatefulProbe.Calls.Count != 2 || StatefulProbe.Calls[1].Value != -1 : RootLeaf.Calls.Count != 1))
            throw new InvalidOperationException("R29: a later request opted in a run that started without intervention");
    }
}
