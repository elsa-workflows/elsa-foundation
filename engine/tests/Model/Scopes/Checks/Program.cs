using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Partitions;
using Elsa.Workflows.Engine.Simulation;
using Elsa.Workflows.Engine.Simulation.Native;

if (args is ["--read-list"]) { foreach (var name in ReadWitness.Names) Console.WriteLine(name); return; }
if (args is ["--read"]) { ReadWitness.Run(); return; }
var cases = (from mode in new[] { Modes.Balanced, Modes.Durable } from nested in new[] { false, true } from reload in new[] { false, true }
    select (mode, nested, reload, agenda: false)).Concat(from nested in new[] { false, true } select (mode: Modes.Durable, nested, reload: true, agenda: true)).ToArray();
string Name((string mode, bool nested, bool reload, bool agenda) c) => c.agenda ? $"lexical:agenda-reload,{c.mode},nested={c.nested}" : $"lexical:cross-phase,{c.mode},nested={c.nested},reload={c.reload}";
if (args is ["--list"]) { foreach (var c in cases) Console.WriteLine(Name(c)); foreach (var name in LifecycleWitness.Names.Concat(SafetyWitness.Names).Concat(OwnershipWitness.Names).Concat(ReaderWitness.Names).Concat(ReadWitness.Names)) Console.WriteLine(name); return; }
if (args.Length != 0) throw new ArgumentException("Use --list, --read-list, --read or no argument.");
foreach (var c in cases)
{
    var world = new World(new Config(2, 1, Flaw.None, Native: true)) { Auto = true };
    var target = InstanceRef.In(0, "scope-proof"); var owner = 0;
    Actor Actor() => world.Of(owner, 0);
    var session = TestWf.Node<ScopeSession>("session").With(
        TestWf.Sequence("entry", Wf.Set("change", "counter", 1), Wf.Set("fallback", "outer-read", Binding.Var("outer")), TestWf.Event("wait", "entry-release")),
        Wf.Set("action", "observed", Binding.Var("counter")));
    var root = c.nested ? TestWf.Flowchart("flow", [session, Wf.Set("returned", "returned", true)], [new("session", "returned")]) : session;
    NativeWorkflows.Registry.Add(Wf.Workflow("scope-proof", root, ("outer", 7)));
    void Check(bool ok, string reason) { if (!ok) throw new InvalidOperationException(reason); }
    void Apply(Act act) { world.Apply(act); if (world.Check() is { } error) throw new InvalidOperationException("Kernel: " + error); }
    void Drain(bool scheduledCut = false)
    {
        for (var i = 0; i < 100; i++)
        {
            var actor = Actor();
            Apply(new("poll", actor.Id)); if (actor.Worker.NeedsLoad) Apply(new("load", actor.Id));
            if (actor.Worker.Ready.Contains(target.Id)) Apply(new("turn", actor.Id, S: target.Id));
            else if (!actor.Worker.NeedsFlush && !actor.Worker.NeedsMeet) return;
            if (actor.Worker.NeedsFlush) Apply(new("flush", actor.Id));
            if (scheduledCut && world.Store.Instances.TryGetValue(target.Id, out var row) && Json.Read<NativeState>(row.State).Agenda.Any(w => w.LexicalScope is not null)) return;
            if (actor.Worker.NeedsMeet) Apply(new("meet", actor.Id));
        }
        throw new InvalidOperationException("L0: scope proof exceeded its bounded drain");
    }
    NativeState State() => Json.Read<NativeState>(world.Store.Instances[target.Id].State);
    Apply(new("take", Actor().Id));
    Apply(new("add", M: new("start", target, Kinds.Start, Start: NativeModel.Spec("scope-proof", c.mode)))); Drain(c.agenda);
    var saved = State();
    Check(saved.LexicalScopes is { Count: 1 }, "L2: lexical scope was not stored in the ordinary native checkpoint");
    var resource = saved.LexicalScopes!.Single(); var frame = saved.Frames.Values.Single(f => f.Node == "session");
    Check(resource.Value.Owner == frame.Id && resource.Value.Values["counter"]!.ToString() == (c.agenda ? "0" : "1"), "L2: lexical owner/value changed");
    if (c.agenda)
    {
        Check(saved.Agenda.Any(w => w.LexicalScope == resource.Key), "L2: scheduled scoped work was not committed before the crash");
        Apply(new("crash", owner)); Apply(new("tick", 20_000)); owner = 1 - owner; Apply(new("take", Actor().Id)); Drain();
        Check(State().LexicalScopes!.Single().Key == resource.Key && State().LexicalScopes!.Single().Value.Values["counter"]!.ToString() == "1", "L2: scheduled lexical work lost its binding across a cold-owner restart");
    }
    if (c.reload)
    {
        Apply(new("crash", owner)); Apply(new("tick", 20_000)); owner = 1 - owner; Apply(new("take", Actor().Id)); Drain();
        Check(State().LexicalScopes!.Single().Key == resource.Key && State().LexicalScopes!.Single().Value.Values["counter"]!.ToString() == "1", "L2: lexical handle/value changed on reload");
    }
    var wait = world.Store.Subscriptions.Single(s => s.Instance == target.Id && s.Key == "event:entry-release");
    var accepted = world.Store.AddEventAsync(EventRouting.Route(new("event:entry-release", "release", null, world.Time + 120_000), wait)).Result;
    Check(accepted.Added && accepted.Target == target, "Scope release missed its registered creation.");
    Drain();
    var state = State();
    Check(state.Variables.GetValueOrDefault("observed")?.ToString() == "1", "L1: ordinary phase work did not retain the scope value");
    Check(state.Variables["outer-read"]!.ToString() == "7" && !state.Variables.ContainsKey("counter"), "L3: normal fallback or local write ownership changed");
    Check(state.LexicalScopes is null && world.Store.Instances[target.Id].Status == InstanceStatus.Finished, "L4: completed owner leaked a lexical resource");
    if (c.nested) Check(state.Variables["returned"]!.ToString() == "true", "L4: enclosing workflow did not resume");
    Console.WriteLine("PASS " + Name(c));
}
LifecycleWitness.Run();
SafetyWitness.Run();
OwnershipWitness.Run();
ReaderWitness.Run();
ReadWitness.Run();
Console.WriteLine("10/10 ordinary cross-phase scope schedules passed.");

// The resource belongs to this live composite; separate ordinary phases share its declared values.
internal sealed class ScopeSession : CompositeActivity
{
    public ScopeSession() { }
    protected internal override void Execute(CompositeContext context)
    {
        var scope = context.CreateLexicalScope(new Dictionary<string, JsonNode?> { ["counter"] = Values.From(0) });
        context.SetState(scope);
        Schedule(context, "entry");
    }
    protected internal override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        if (child.Node == "entry") Schedule(context, "action");
        else context.Complete();
    }
    private static void Schedule(CompositeContext context, string node) =>
        context.ScheduleInScope(context.Children.Single(n => n.Id == node), context.ReadState<string>()!);
}
