using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Simulation.Native;
using static Elsa.Workflows.Engine.Model.Binding;
using static Elsa.Workflows.Engine.Model.Scopes.Checks.ScopeRun;
using static Elsa.Workflows.Engine.Model.TestWf;
using static Elsa.Workflows.Engine.Model.Wf;

namespace Elsa.Workflows.Engine.Model.Scopes.Checks;

/// <summary>The variables of a reusable activity's body and of a container, over waits, crashes, faults and cancellation.</summary>
internal static class ScopeChecks
{
    public static IEnumerable<(string Name, Action Run)> All()
    {
        foreach (var nested in new[] { false, true })
        {
            foreach (var mode in new[] { Modes.Balanced, Modes.Durable })
            {
                var where = $" ({mode}{(nested ? ", in a flowchart" : "")})";
                yield return ("a body keeps its variables over waits and a crash" + where, () => BodyKeepsItsVariables(mode, nested));
                yield return ("two bodies with the same names stay separate, the first ends first" + where, () => SiblingsStaySeparate(mode, nested, "A", "B"));
                yield return ("two bodies with the same names stay separate, the second ends first" + where, () => SiblingsStaySeparate(mode, nested, "B", "A"));
                yield return ("a nested container writes to the variables around it" + where, () => NestedContainerWritesAround(mode, nested));
                yield return ("a body sees nothing of the container around it" + where, () => BodySeesNothingAround(mode, nested));
                yield return ("a faulted body takes only its own variables along" + where, () => FaultTakesOnlyItsOwn(mode, nested));
                yield return ("a container that faults while a branch waits takes its variables along" + where, () => FaultTakesTheWaitingBranch(mode, nested));
                yield return ("a container in a loop starts each pass from the declared values" + where, () => EachPassStartsFresh(mode, nested));
                yield return ("a run that continues past its incidents keeps no scopes of what faulted" + where, () => IncidentKeepsNone(mode, nested));
                yield return ("a cancelled body that waits takes its variables along" + where, () => WaitingLoserTakesItsOwn(mode, nested));
                yield return ("a cancelled run keeps no scopes" + where, () => EndedRunKeepsNone(mode, nested, NativeKinds.Cancel));
                yield return ("a terminated run keeps no scopes" + where, () => EndedRunKeepsNone(mode, nested, Kinds.Terminate));
            }
            // Only Durable stores that a body is scheduled before the body starts.
            yield return ("a scheduled body survives a crash before it runs" + (nested ? " (in a flowchart)" : ""), () => ScheduledBodySurvivesACrash(nested));
            yield return ("a cancelled body that has not started takes its variables along" + (nested ? " (in a flowchart)" : ""), () => ScheduledLoserTakesItsOwn(nested));
        }
    }

    private static void BodyKeepsItsVariables(string mode, bool nested)
    {
        var body = Sequence("body",
            Set("first", "counter", Expr("counter + 1")),
            ForEach("loop", Literal(new[] { 7 }), Sequence("pass",
                Set("shadow", "item-before", Var("currentItem")),
                Set("change", "currentItem", 8),
                Set("changed", "item-after", Var("currentItem")))),
            Set("restored", "item-outside", Var("currentItem")),
            Node<Gate>("wait"),
            Set("second", "counter", Expr("counter + 1")));
        var run = new ScopeRun(mode, nested, GraphActivity("activity", new GraphBoundary
        {
            Inputs = [new("start")],
            Variables = [new("counter", Expr("start * 10")), new("currentItem", Literal(99)), new("item-before"), new("item-after"), new("item-outside")],
            Outputs = [new("total", Expr("counter + start"))],
        }, body, ("start", Var("outer"))).Capture("result", "total"), ("outer", 4), ("counter", 1000), ("result", null));
        run.Drain();
        Check(run.Local("activity", "counter") == "41" && run.Local("activity", "start") == "4", "the body's variables did not start from its inputs");
        Check(run.Local("activity", "item-before") == "7" && run.Local("activity", "item-after") == "8" && run.Local("activity", "item-outside") == "99",
            "a loop's own variable did not hide the body's variable of that name, or changed it");
        run.MoveAtRest();
        run.Open("wait");
        Check(run.Variable("result") == "46", "the body lost a value over its wait");
        Check(run.Variable("counter") == "1000", "the body wrote to the workflow's variable of the same name");
        run.CheckFinished(nested);
    }

    private static void ScheduledBodySurvivesACrash(bool nested)
    {
        var run = new ScopeRun(Modes.Durable, nested, GraphActivity("activity", Counting, Sequence("body", Set("add", "counter", Expr("counter + 1")), Node<Gate>("wait"))));
        run.Drain(stop: state => state.Agenda.Any(work => work.LexicalScope is not null));
        Check(run.Local("activity", "counter") == "0", "the body ran before the crash");
        run.Move();
        Check(run.Local("activity", "counter") == "1", "the body lost its variables with the host that scheduled it");
        run.Open("wait");
        run.CheckFinished(nested);
    }

    private static void SiblingsStaySeparate(string mode, bool nested, string first, string second)
    {
        Node Counter(string name, int step) => GraphActivity(name, Counting, Sequence("body-" + name,
            Set("before-" + name, "counter", Expr($"counter + {step}")), Node<Gate>("wait-" + name),
            Set("after-" + name, "counter", Expr($"counter + {step}")), Node<Gate>("end-" + name))).Capture("result-" + name, "counter");
        var run = new ScopeRun(mode, nested, Parallel("pair", null, Counter("A", 1), Counter("B", 10)), ("result-A", null), ("result-B", null));
        run.Drain();
        run.Open("wait-" + first);
        run.MoveAtRest();
        Check(run.Local(first, "counter") == (first == "A" ? "2" : "20") && run.Local(second, "counter") == (second == "A" ? "1" : "10"),
            "one body's write reached the other");
        run.Open("end-" + first);
        Check(run.Owners() == second, "the finished body kept its variables, or took the other's along");
        run.Open("wait-" + second);
        run.Open("end-" + second);
        Check(run.Variable("result-A") == "2" && run.Variable("result-B") == "20", "a body returned a wrong value");
        run.CheckFinished(nested);
    }

    private static void NestedContainerWritesAround(string mode, bool nested)
    {
        var inner = Sequence("inner", Set("add-own", "own", Expr("own + 1")), Set("add-total", "total", Expr("total + own")), Node<Gate>("wait"),
            Set("add-again", "total", Expr("total + own")), Set("add-hidden", "hidden", Expr("hidden + 1"))).Declaring(("own", 1), ("hidden", 50));
        var outer = Sequence("around", inner, Set("read", "observed", Expr("total + ' ' + hidden"))).Declaring(("total", 10), ("hidden", 5));
        var run = new ScopeRun(mode, nested, outer, ("total", 1000), ("observed", null));
        run.Drain();
        Check(run.Owners() == "around inner" && run.Local("around", "total") == "12", "the nested container did not write to the variable around it");
        run.MoveAtRest();
        run.Open("wait");
        Check(run.Variable("observed") == "14 5", "a write went to the wrong container's variable");
        Check(run.Variable("total") == "1000", "a container wrote to the workflow's variable of the same name");
        run.CheckFinished(nested);
    }

    private static void BodySeesNothingAround(string mode, bool nested)
    {
        var activity = GraphActivity("activity", new GraphBoundary { Variables = [new("seen")], Outputs = [new("seen", Var("seen"))] },
            Sequence("body", Set("look", "seen", Var("total")), Set("write", "total", 1), Node<Gate>("wait"))).Capture("seen", "seen");
        var run = new ScopeRun(mode, nested, Sequence("around", activity, Set("read", "observed", Var("total"))).Declaring(("total", 10)), ("seen", "nothing yet"), ("observed", null));
        run.Drain();
        run.MoveAtRest();
        run.Open("wait");
        Check(run.Variable("seen") is null && run.Variable("observed") == "10", "the body read or changed a variable of the container around it");
        run.CheckFinished(nested);
    }

    private static void FaultTakesOnlyItsOwn(string mode, bool nested)
    {
        var run = new ScopeRun(mode, nested, Parallel("pair", 1, Waiting("A"),
            GraphActivity("B", Counting, Sequence("body-B", Node<Gate>("wait-B"), Node<ExpectedFault>("fault")))));
        run.Drain();
        Check(run.Owners() == "A B", "a body did not start with its variables");
        run.Open("wait-B");
        Check(run.Status == InstanceStatus.Running && run.Owners() == "A", "the faulted body kept its variables, or took the other's along");
        run.MoveAtRest();
        run.Open("wait-A");
        run.CheckFinished(nested);
    }

    private static void FaultTakesTheWaitingBranch(string mode, bool nested)
    {
        var faulting = Parallel("around", null, Node<Gate>("waits"), Sequence("faults", Node<Gate>("wait"), Node<ExpectedFault>("fault"))).Declaring(("total", 10));
        var run = new ScopeRun(mode, nested, Parallel("pair", 1, Waiting("A"), faulting));
        run.Drain();
        Check(run.Owners() == "A around", "a branch did not start with its variables");
        run.Open("wait");
        Check(run.Status == InstanceStatus.Running && run.Owners() == "A", "the faulted container kept its variables, or took the other branch's along");
        run.MoveAtRest();
        run.Open("wait-A");
        run.CheckFinished(nested);
    }

    private static void EachPassStartsFresh(string mode, bool nested)
    {
        var pass = Sequence("pass", Set("add", "count", Expr("count + 1")), Node<Gate>("wait"), Set("sum", "observed", Expr("observed + ' ' + count"))).Declaring(("count", 5));
        var run = new ScopeRun(mode, nested, ForEach("loop", Literal(new[] { 1, 2 }), pass), ("observed", "passes:"));
        run.Drain();
        run.Open("wait");
        run.MoveAtRest();
        run.Open("wait");
        Check(run.Variable("observed") == "passes: 6 6", "a pass did not start from the declared values");
        run.CheckFinished(nested);
    }

    private static void IncidentKeepsNone(string mode, bool nested)
    {
        // The body ends without the outcome that the activity needs, so the activity faults, and the loop around it ends faulted.
        var activity = GraphActivity("activity", new GraphBoundary { Variables = [new("counter", Literal(0))], CompleteOutcomes = new Dictionary<string, string> { ["done"] = "Done" } },
            Node<Gate>("wait"));
        var run = new ScopeRun(mode, nested, Parallel("pair", null, ForEach("loop", Literal(new[] { 1, 2 }), activity).Declaring(("total", 10)), Node<Gate>("other")),
            IncidentStrategy.ContinueWithIncidents);
        run.Drain();
        Check(run.Owners() == "activity loop", "the loop and the activity did not start with their variables");
        run.Open("wait");
        Check(run.Status == InstanceStatus.Running && run.Owners() == "", "what faulted kept its variables");
        run.MoveAtRest();
        run.Open("other");
        Check(run.Status == InstanceStatus.Finished, "the run did not finish");
        run.CheckNoScopes();
    }

    private static void WaitingLoserTakesItsOwn(string mode, bool nested)
    {
        var run = new ScopeRun(mode, nested, Parallel("pair", 1, Waiting("A"), Node<Gate>("winner")));
        run.Drain();
        Check(run.Owners() == "A", "the body did not start with its variables");
        run.Open("winner");
        run.CheckFinished(nested);
    }

    private static void ScheduledLoserTakesItsOwn(bool nested)
    {
        // The activity schedules its body behind the second branch, which ends first and cancels it.
        var run = new ScopeRun(Modes.Durable, nested, Parallel("pair", 1, GraphActivity("A", Counting, Set("escape", "escaped", true)).Capture("ran", "counter"), Set("winner", "winner", true)), ("ran", null));
        run.Drain(stop: state => state.Agenda.Any(work => work.LexicalScope is not null));
        Check(run.Owners() == "A" && run.Variable("winner") is null, "the activity had not scheduled its body when the other branch ended");
        run.Drain();
        Check(run.Variable("ran") is null && run.Variable("winner") == "true", "the cancelled body ran");
        run.CheckFinished(nested);
    }

    private static void EndedRunKeepsNone(string mode, bool nested, string kind)
    {
        var run = new ScopeRun(mode, nested, Parallel("pair", null, Waiting("A"), Waiting("B")));
        run.Drain();
        Check(run.Owners() == "A B", "a body did not start with its variables");
        run.Send(kind);
        Check(run.Status == InstanceStatus.Cancelled, "the run did not end");
        run.CheckNoScopes();
        run.Move();
        run.Open("wait-A");
        Check(run.Status == InstanceStatus.Cancelled, "a late message revived the run");
        run.CheckNoScopes();
    }

    private static readonly GraphBoundary Counting = new() { Variables = [new("counter", Literal(0))], Outputs = [new("counter", Var("counter"))] };

    private static Node Waiting(string name) => GraphActivity(name, Counting, Sequence("body-" + name, Node<Gate>("wait-" + name)));

    private static Node Declaring(this Node container, params (string Name, JsonNode? Value)[] variables)
    {
        container.CompositeVariables = variables.ToDictionary(v => v.Name, v => new NativeCompositeVariable(new JsonObject(), v.Value), StringComparer.Ordinal);
        return container;
    }
}

internal sealed class ExpectedFault : Activity
{
    protected override ValueTask<Transition> ExecuteAsync(TestContext context) => new(Fault("expected", "The check asks for this fault."));
}
