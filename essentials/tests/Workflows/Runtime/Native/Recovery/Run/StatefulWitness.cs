using System.Text.Json.Nodes;
using Kernel.Durable;
using Kernel.Native;
using Kernel.Runtime;
using Kernel.Sim;
using Kernel.Sim.Native;

internal static class StatefulWitness
{
    private static string[] Cuts => ["steady", "lost-before-apply", "lost-answer", "cancel-fault", "terminate-staged"];
    private static string[] Parents => ["root", "sequence", "parallel", "foreach"];
    internal static IEnumerable<string> Names => from m in new[] { Modes.Balanced, Modes.Durable } from p in Parents from f in new[] { false, true } from cut in Cuts
        select $"recovery:stateful,{m},parent={p},startFault={f},cut={cut}";
    internal static void Run()
    {
        foreach (var mode in new[] { Modes.Balanced, Modes.Durable }) foreach (var parent in Parents) foreach (var startFault in new[] { false, true }) foreach (var cut in Cuts) Run(mode, parent, startFault, cut);
    }
    private static void Run(string mode, string parent, bool startFault, string cut)
    {
        StatefulProbe.Calls.Clear(); StatefulProbe.StartFault = startFault; StatefulProbe.Faults = 2;
        var world = new World(new Config(2, 1, Flaw.None, Native: true)) { Auto = true }; var target = InstanceRef.In(0, "stateful-proof"); var owner = 0;
        Actor Actor() => world.Of(owner, 0);
        var leaf = Wf.Node<StatefulProbe>("leaf", ("Value", Binding.Var(parent == "foreach" ? "currentItem" : "value")), ("Data", Binding.Literal(new JsonObject { ["kept"] = 9 })));
        var body = parent == "foreach" ? TestWf.ForEach("parent", Binding.Literal(new[] { 17, 19 }), leaf) : parent == "parallel"
            ? TestWf.Parallel("parent", null, leaf, TestWf.Sequence("sibling", TestWf.Event("change", "change"), Wf.Set("changed", "value", -1)))
            : TestWf.Sequence("parent", leaf, Wf.Set("after", "after", 1));
        var wf = Wf.Workflow("stateful-proof", parent == "root" ? leaf : Wf.Node<AbsorbRecoveryFault>("outer").With(body), ("value", 17));
        wf.InterventionRequested = true; NativeWorkflows.Registry.Add(wf);
        NativeState State() => Json.Read<NativeState>(world.Store.Instances[target.Id].State);
        void Check(bool yes, string why) { if (!yes) throw new InvalidOperationException(why); }
        void CheckContexts() => Check(StatefulProbe.Calls.All(c => c.RecoverySource ==
            State().Retries?.Values.SingleOrDefault(r => r.Successor == c.Frame)?.Source.Id), "R46: stateful context lost or invented its immediate recovery predecessor");
        void Apply(Act a)
        {
            world.Apply(a);
            CheckWorld();
        }
        void Release(SubscriptionRow wait, string id, string payload)
        {
            var release = Events.Route(new("event:go", id, Values.From(payload)!.ToJsonString(), world.Time + 120_000), wait);
            var accepted = world.Store.AddEventAsync(release).Result;
            Check(accepted is { Added: true } && accepted.Target == target, "Stateful release missed the registered creation.");
            world.Oracle.Note(release.Message);
            CheckWorld();
        }
        void CheckWorld()
        {
            if (world.Store.Instances.TryGetValue(target.Id, out var row) && row.Status == InstanceStatus.Faulted)
                throw new InvalidOperationException("R32: stateful reported fault ended instead of retaining its invocation");
            if (world.Check() is { } error) throw new InvalidOperationException("Kernel: " + error);
        }
        void Drain(string? staged = null)
        {
            for (var i = 0; i < 100; i++)
            {
                var actor = Actor(); Apply(new("poll", actor.Id)); if (actor.Worker.NeedsLoad) Apply(new("load", actor.Id));
                if (actor.Worker.Ready.Contains(target.Id)) Apply(new("turn", actor.Id, S: target.Id));
                else if (!actor.Worker.NeedsFlush && !actor.Worker.NeedsMeet) return;
                if (actor.Worker.NeedsFlush)
                {
                    Apply(new("flush", actor.Id));
                    if (staged is not null && world.Store.Journal.Values.Any(j => j.Entries.Contains("recovery:" + staged + ":", StringComparison.Ordinal))) return;
                }
                if (actor.Worker.NeedsMeet) Apply(new("meet", actor.Id));
            }
            throw new InvalidOperationException("R0: stateful witness exceeded bounded drain");
        }
        void Reload() { Apply(new("crash", owner)); Apply(new("tick", 20_000)); owner = 1 - owner; Apply(new("take", Actor().Id)); Drain(); }
        void Name(string id, string name, string payload) => Apply(new("add", M: new(id, target, NativeKinds.Resume, Json.Write(new ResumeStimulus(name, Values.From(payload))), TargetCreation: 1)));
        Apply(new("take", Actor().Id)); Apply(new("add", M: new("start", target, Kinds.Start, Start: NativeModel.Spec(wf.Id, mode) with { Creation = new(1, 0, "stateful-proof") }))); Drain();
        SubscriptionRow? oldWait = null;
        if (!startFault)
        {
            oldWait = world.Store.Subscriptions.Single(s => s.Instance == target.Id && s.Key == "event:go"); Reload();
            if (parent == "parallel") { Name("change", "change", "change"); Drain(); }
            // Two actual competing wait-addressed deliveries queue two resumes before either is processed.
            Release(oldWait, "old-1", "old-payload");
            Release(oldWait, "old-2", "duplicate-payload"); Drain();
        }
        var source = State().Frames.Values.SingleOrDefault(f => f.Node == "leaf");
        Check(source?.Intervention is not null && StatefulProbe.Calls.Count == (startFault ? 1 : 2), "R32: stateful reported fault lost its continuing invocation or replayed a resume");
        CheckContexts();
        Check(source!.RecoveryInputs?["Value"]?.ToString() == "17" && source.RecoveryInputs["Data"]?["kept"]?.ToString() == "9" && !State().Waits.Values.Any(w => w.Frame == source.Id) && !State().Agenda.Any(w => w.Frame == source.Id),
            "R33: stateful fault lost detached pins or retained runnable consumed waits");
        if (!startFault) Check(source.State?["Marker"]?.ToString() == "first" && StatefulProbe.Calls[1].Value == 17 && StatefulProbe.Calls[1].Kept == 9,
            "R34: Resume reevaluated changed bindings or lost its retained private state");
        void Cancel(bool staged)
        {
            var calls = StatefulProbe.Calls.Count;
            Apply(new("add", M: new("cancel", target, staged ? Kinds.Terminate : NativeKinds.Cancel, TargetCreation: 1))); Drain();
            Check(world.Store.Instances[target.Id].Status == InstanceStatus.Cancelled && StatefulProbe.Calls.Count == calls + (staged ? 1 : 0),
                "R41: stateful cancellation changed normal wake order or resumed ended work");
            var history = Json.Write(State().Retries); NativeWorkflows.Registry.Remove(wf.Id);
            Apply(new("add", M: new("query", target, ReceiptQuery.Kind, Json.Write(new ReceiptQuery("unknown", "probe")), ReplyTo: ReplyTo.Of("outside", "query", world.Time + 120_000), TargetCreation: 1))); Drain();
            Check(Json.Write(State().Retries) == history && world.Deliveries.Select(d => d.Reply.Item).OfType<Admission>().LastOrDefault()?.Result == "UnknownInvocation",
                "R41: stateful terminal metadata hydrated authored material or altered history");
            CheckContexts();
            Console.WriteLine($"PASS recovery:stateful,{mode},parent={parent},startFault={startFault},cut={cut}");
        }
        if (cut == "cancel-fault") { Cancel(false); return; }
        var archive = Json.Write(source); Reload();
        var retry = new NativeRetry("stateful-retry", source.Id, source.Intervention!.Id, "repair dependency");
        Apply(new("add", M: new("retry", target, NativeRetry.Kind, Json.Write(retry), TargetCreation: 1)));
        if (cut.StartsWith("lost-", StringComparison.Ordinal))
        {
            var prepared = false;
            for (var i = 0; i < 100 && !prepared; i++)
            {
                var actor = Actor(); Apply(new("poll", actor.Id)); if (actor.Worker.NeedsLoad) Apply(new("load", actor.Id));
                if (actor.Worker.Ready.Contains(target.Id)) Apply(new("turn", actor.Id, S: target.Id));
                prepared = actor.Worker.Queued > 0 && actor.Worker.Messages.Any(m => m.Id == "retry" && m.Taken);
                if (!prepared && actor.Worker.NeedsFlush) Apply(new("flush", actor.Id)); if (!prepared && actor.Worker.NeedsMeet) Apply(new("meet", actor.Id));
            }
            Check(prepared, "R42: stateful uncertainty missed retry preparation"); var calls = StatefulProbe.Calls.Count; var row = world.Store.Instances[target.Id];
            world.Auto = false; var actorAtCut = Actor(); var call = actorAtCut.Calls.Count; Apply(new("flush", actorAtCut.Id));
            Check(actorAtCut.Calls.Count == call + 1 && actorAtCut.Calls[call].Kind == "commit", "R42: stateful uncertainty missed physical commit");
            Apply(new(cut == "lost-answer" ? "exec" : "lose", actorAtCut.Id, call));
            Check(cut == "lost-answer" ? State().Retries?.Count == 1 : world.Store.Instances[target.Id] == row, "R42: stateful uncertainty crossed wrong boundary");
            Apply(new("answer", actorAtCut.Id, call, Flag: true)); Check(StatefulProbe.Calls.Count == calls, "R42: unknown commit answer executed fresh stateful work");
            world.Auto = true; Reload();
        }
        else Drain(retry.Id);
        var work = State().Agenda.SingleOrDefault(w => !w.Resume && w.Node == "leaf");
        if (!cut.StartsWith("lost-", StringComparison.Ordinal))
        {
        Check(work is not null && work.Frame != source.Id && work.Attempt == 0 && work.Payload is null && work.Wait is null && work.OperationKey == source.OperationKey && StatefulProbe.Calls.Count == (startFault ? 1 : 2),
            "R35: stateful retry did not stage a fresh non-resume invocation");
            if (cut == "terminate-staged") { Cancel(true); return; }
            Reload();
        }
        var fresh = State().Frames.Values.Single(f => f.Node == "leaf");
        Check(fresh.Id == State().Retries![retry.Id].Successor && fresh.State?["Marker"]?.ToString() == "fresh" && Json.Write(State().Retries![retry.Id].Source) == archive && StatefulProbe.Calls.Last().Phase == "start" && StatefulProbe.Calls.Last().Value == 17,
            "R36: successor replayed private state/payload, changed pins or mutated forensic source");
        CheckContexts();
        Reload(); // Persist and restore the successor’s newly registered waits before any new delivery.
        var currentWait = world.Store.Subscriptions.Single(s => s.Instance == target.Id && s.Key == "event:go");
        if (oldWait is not null)
        {
            Check(oldWait.Wait != currentWait.Wait, "R37: successor reused an old wait identity"); var count = StatefulProbe.Calls.Count;
            Release(oldWait, "late-old", "late-old"); Drain();
            Check(StatefulProbe.Calls.Count == count && State().Frames.ContainsKey(fresh.Id), "R37: old occurrence-addressed delivery resumed the successor");
        }
        var beforeReplay = StatefulProbe.Calls.Count;
        foreach (var replay in new[] { retry, retry with { Reason = "conflict" }, retry with { Id = "stale-source" } })
        { Apply(new("add", M: new("control-" + replay.Id + replay.Reason, target, NativeRetry.Kind, Json.Write(replay), ReplyTo: ReplyTo.Of("outside", replay.Id, world.Time + 120_000), TargetCreation: 1))); Drain(); }
        Check(StatefulProbe.Calls.Count == beforeReplay && world.Deliveries.Select(d => d.Reply.Item).OfType<NativeRetryResult>().TakeLast(3).Select(r => r.Result).SequenceEqual(new[] { "Duplicate", "Conflict", "NotEligible" }),
            "R43: stateful control replay changed its live successor");
        // Name lookup has no occurrence address. A late name-only stimulus intentionally resolves the NEW wait.
        Name("late-name", "go", "newly-accepted-name"); Drain();
        var repeated = State().Frames.Values.SingleOrDefault(f => f.Node == "leaf");
        Check(repeated?.Intervention is not null && repeated.Id == fresh.Id && repeated.State?["Marker"]?.ToString() == "fresh",
            "R43: repeated stateful fault advanced or changed the retained occurrence");
        CheckContexts();
        var second = new NativeRetry("stateful-retry-2", repeated!.Id, repeated.Intervention!.Id, "second repair");
        Apply(new("add", M: new("retry-2", target, NativeRetry.Kind, Json.Write(second), TargetCreation: 1))); Drain(second.Id);
        Check(State().Agenda.Single(w => !w.Resume && w.Node == "leaf").Frame != fresh.Id && State().Retries!.Count == 2,
            "R43: repeated stateful repair failed to commit its fresh obligation");
        Reload(); Name("repaired-name", "go", "repaired-name"); Drain();
        if (parent == "foreach") { Name("next-item", "go", "next-item"); Drain(); }
        if (parent == "parallel" && startFault) { Name("sibling", "change", "change"); Drain(); }
        Check(world.Store.Instances[target.Id].Status == InstanceStatus.Finished && StatefulProbe.Calls.Last().Payload == (parent == "foreach" ? "next-item" : "repaired-name") &&
            StatefulProbe.Calls.Take(startFault ? 3 : 4).Select(c => c.Operation).Distinct().Count() == 1 && StatefulProbe.Calls.All(c => c.Kept == 9),
            "R38: fresh name-based delivery failed, operation changed or mutable JSON escaped its snapshot");
        CheckContexts();
        Console.WriteLine($"PASS recovery:stateful,{mode},parent={parent},startFault={startFault},cut={cut}");
    }
}
internal sealed class StatefulProbe : StatefulActivity<int, JsonObject, string>
{
    public StatefulProbe() { }
    [Input] public int Value { get; set; }
    [Input] public JsonObject Data { get; set; } = new();
    internal static bool StartFault;
    internal static int Faults;
    internal static readonly List<(string Phase, string Frame, string Operation, int Value, int Kept, string? Payload, string? RecoverySource)> Calls = [];
    protected override ValueTask<Transition> ExecuteAsync(StartContext<string> context)
    {
        Calls.Add(("start", context.FrameId, context.OperationKey, Value, Data["kept"]!.GetValue<int>(), null, context.RecoverySource)); Data["kept"] = -1;
        return ValueTask.FromResult(Calls.Count == 1 && StartFault && Faults-- > 0 ? Fault("stateful-dependency", "repair") : Suspend(new JsonObject { ["Marker"] = Calls.Count == 1 ? "first" : "fresh" }, TestWf.EventWait("go"), TestWf.EventWait("other")));
    }
    protected override ValueTask<Transition> ResumeAsync(ResumeContext<JsonObject, string> context)
    {
        Calls.Add(("resume", context.FrameId, context.OperationKey, Value, Data["kept"]!.GetValue<int>(), context.Trigger, context.RecoverySource)); Data["kept"] = -2; context.State["Marker"] = "authored-mutation";
        return ValueTask.FromResult(Faults-- > 0 ? Fault("stateful-dependency", "repair") : Complete(Value));
    }
}
