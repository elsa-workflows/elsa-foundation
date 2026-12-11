using System.Text.Json.Nodes;
using Kernel.Durable;
using Kernel.Native;
using Kernel.Runtime;
using Kernel.Sim;
using Kernel.Sim.Native;

// A step suspended with recovery material, resumed after its workflow changed: the instance ends Faulted after one
// delivery, with nothing left to run, and the step does not run again. Before, the turn threw on every delivery.
internal static class MaterialChangeWitness
{
    internal static IEnumerable<string> Names => (from m in new[] { Modes.Balanced, Modes.Durable } select $"recovery:material-changed-ends-faulted,{m}")
        .Append("recovery:material-changed-scheduled-retry-ends-faulted,Durable").Append("recovery:material-changed-scheduled-retry-ends-faulted,Durable,node-removed");

    internal static void Run()
    {
        foreach (var mode in new[] { Modes.Balanced, Modes.Durable }) Run(mode);
        RunScheduledRetry(removeNode: false);
        RunScheduledRetry(removeNode: true);
    }

    // An accepted retry whose workflow changes before the successor's Continue turn: the successor never starts, and the
    // run ends Faulted in that turn rather than throw on every delivery.
    private static void RunScheduledRetry(bool removeNode)
    {
        StatefulProbe.Calls.Clear(); StatefulProbe.StartFault = true; StatefulProbe.Faults = 1;
        var world = new World(new Config(2, 1, Flaw.None, Native: true)) { Auto = true }; var target = InstanceRef.In(0, "material-retry"); var owner = 0;
        Actor Actor() => world.Of(owner, 0);
        Workflow Build(int kept, string id = "leaf") => Wf.Workflow("material-retry",
            Wf.Node<StatefulProbe>(id, ("Value", Binding.Var("value")), ("Data", Binding.Literal(new JsonObject { ["kept"] = kept }))), ("value", 17));
        var wf = Build(9); wf.InterventionRequested = true; NativeWorkflows.Registry.Add(wf);
        NativeState State() => Json.Read<NativeState>(world.Store.Instances[target.Id].State);
        void Check(bool yes, string why) { if (!yes) throw new InvalidOperationException(why); }
        void Apply(Act a) { world.Apply(a); if (world.Check() is { } error) throw new InvalidOperationException("Kernel: " + error); }
        void Drain(bool stopAtRetry = false)
        {
            for (var i = 0; i < 100; i++)
            {
                var actor = Actor(); Apply(new("poll", actor.Id)); if (actor.Worker.NeedsLoad) Apply(new("load", actor.Id));
                if (actor.Worker.Ready.Contains(target.Id)) Apply(new("turn", actor.Id, S: target.Id));
                else if (!actor.Worker.NeedsFlush && !actor.Worker.NeedsMeet) return;
                if (actor.Worker.NeedsFlush)
                {
                    Apply(new("flush", actor.Id));
                    if (stopAtRetry && world.Store.Journal.Values.Any(j => j.Entries.Contains("recovery:operator-1:", StringComparison.Ordinal))) return;
                }
                if (actor.Worker.NeedsMeet) Apply(new("meet", actor.Id));
            }
            throw new InvalidOperationException("R0: material-changed retry witness exceeded bounded drain");
        }
        Apply(new("take", Actor().Id));
        Apply(new("add", M: new("start", target, Kinds.Start, Start: NativeModel.Spec(wf.Id, Modes.Durable) with { Creation = new(1, 0, "material-retry") }))); Drain();
        var source = State().Frames.Values.Single(f => f.Node == "leaf");
        Check(source.Intervention is not null && StatefulProbe.Calls.Count == 1, "M5: the step did not fault into an intervention");

        var request = new NativeRetry("operator-1", source.Id, source.Intervention!.Id, "dependency repaired");
        Apply(new("add", M: new("retry", target, NativeRetry.Kind, Json.Write(request), ReplyTo: ReplyTo.Of("outside", "retry", world.Time + 120_000), TargetCreation: 1)));
        Drain(stopAtRetry: true);
        Check(State().Agenda.Any(w => w.RetrySource == source.Id) && StatefulProbe.Calls.Count == 1, "M6: the retry was not accepted and scheduled before its Continue turn");
        var successor = State().Agenda.Single(w => w.RetrySource == source.Id).Frame;

        var changed = removeNode ? Build(9, "renamed-leaf") : Build(10); changed.InterventionRequested = true; NativeWorkflows.Registry.Add(changed);
        world.Oracle.Fragiles[target.Id] = true;     // the changed workflow makes this instance fail
        Apply(new("crash", owner)); Apply(new("tick", 20_000)); owner = 1 - owner; Apply(new("take", Actor().Id)); Drain();

        var row = world.Store.Instances[target.Id];
        var ended = Json.Read<NativeState>(row.State);
        Check(row.Status == InstanceStatus.Faulted && ended.Frames.Count == 0 && ended.Agenda.Count == 0 && ended.Waits.Count == 0,
            $"M7: the instance did not end Faulted on the scheduled retry (status {row.Status})");
        Check(StatefulProbe.Calls.Count == 1, "M8: the retried step ran on changed material");
        var journal = string.Join("|", world.Store.Journal.Values.Where(j => j.Instance == target.Id).Select(j => j.Entries));
        Check(journal.Contains($"\"f:{successor}:leaf\"", StringComparison.Ordinal) && !journal.Contains("\"x:", StringComparison.Ordinal),
            $"M10: the retry's successor that met the changed material is not journaled faulted ({journal})");
        Console.WriteLine($"PASS recovery:material-changed-scheduled-retry-ends-faulted,Durable{(removeNode ? ",node-removed" : "")}");
    }

    private static void Run(string mode)
    {
        StatefulProbe.Calls.Clear(); StatefulProbe.StartFault = false; StatefulProbe.Faults = 0;
        var world = new World(new Config(2, 1, Flaw.None, Native: true)) { Auto = true }; var target = InstanceRef.In(0, "material-changed"); var owner = 0;
        Actor Actor() => world.Of(owner, 0);
        Workflow Build(int kept) => Wf.Workflow("material-changed",
            Wf.Node<StatefulProbe>("leaf", ("Value", Binding.Var("value")), ("Data", Binding.Literal(new JsonObject { ["kept"] = kept }))), ("value", 17));
        var wf = Build(9); wf.InterventionRequested = true; NativeWorkflows.Registry.Add(wf);
        void Check(bool yes, string why) { if (!yes) throw new InvalidOperationException(why); }
        void Apply(Act a) { world.Apply(a); if (world.Check() is { } error) throw new InvalidOperationException("Kernel: " + error); }
        void Drain()
        {
            for (var i = 0; i < 100; i++)
            {
                var actor = Actor(); Apply(new("poll", actor.Id)); if (actor.Worker.NeedsLoad) Apply(new("load", actor.Id));
                if (actor.Worker.Ready.Contains(target.Id)) Apply(new("turn", actor.Id, S: target.Id));
                else if (!actor.Worker.NeedsFlush && !actor.Worker.NeedsMeet) return;
                if (actor.Worker.NeedsFlush) Apply(new("flush", actor.Id));
                if (actor.Worker.NeedsMeet) Apply(new("meet", actor.Id));
            }
            throw new InvalidOperationException("R0: material-changed witness exceeded bounded drain");
        }
        Apply(new("take", Actor().Id));
        Apply(new("add", M: new("start", target, Kinds.Start, Start: NativeModel.Spec(wf.Id, mode) with { Creation = new(1, 0, "material-changed") }))); Drain();
        var state = Json.Read<NativeState>(world.Store.Instances[target.Id].State);
        Check(state.Frames.Values.Single(f => f.Node == "leaf").RecoveryStateful && StatefulProbe.Calls.Count == 1, "M1: the step did not suspend with recovery material");
        var suspended = state.Frames.Values.Single(f => f.Node == "leaf").Id;

        var changed = Build(10); changed.InterventionRequested = true; NativeWorkflows.Registry.Add(changed);
        Apply(new("crash", owner)); Apply(new("tick", 20_000)); owner = 1 - owner; Apply(new("take", Actor().Id)); Drain();
        var wait = world.Store.Subscriptions.Single(s => s.Instance == target.Id && s.Key == "event:go");
        var release = Events.Route(new("event:go", "go-1", Values.From("payload")!.ToJsonString(), world.Time + 120_000), wait);
        Check(world.Store.AddEventAsync(release).Result is { Added: true }, "M2: the release was not accepted");
        world.Oracle.Note(release.Message);
        world.Oracle.Fragiles[target.Id] = true;     // the changed workflow makes this instance fail: the oracle may see it end Faulted
        Drain();

        var row = world.Store.Instances[target.Id];
        // The simulator keeps no fault output; the code and message (native.recovery-material-changed, "Suspended recovery material
        // is unavailable. ... Start a new instance.") are the model's End. What the store shows is the terminal end after one delivery.
        var ended = Json.Read<NativeState>(row.State);
        Check(row.Status == InstanceStatus.Faulted && ended.Frames.Count == 0 && ended.Agenda.Count == 0 && ended.Waits.Count == 0,
            $"M3: the instance did not end Faulted after one delivery (status {row.Status})");
        Check(StatefulProbe.Calls.Count == 1, "M4: the step ran again on changed material");
        var journal = string.Join("|", world.Store.Journal.Values.Where(j => j.Instance == target.Id).Select(j => j.Entries));
        Check(journal.Contains($"\"f:{suspended}:leaf\"", StringComparison.Ordinal) && !journal.Contains("\"x:", StringComparison.Ordinal),
            $"M9: the step that met the changed material is not journaled faulted ({journal})");
        Console.WriteLine($"PASS recovery:material-changed-ends-faulted,{mode}");
    }
}
