using System.Text.Json.Nodes;
using static Elsa.Workflows.Engine.Model.Binding;
using static Elsa.Workflows.Engine.Model.Wf;
using static Elsa.Workflows.Engine.Model.PrototypeHttp;

using static Elsa.Workflows.Engine.Model.TestWf;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>Every ported activity once, in every mode, and the five HTTP cases, on the in-memory store.</summary>
internal static class Smoke
{
    public const string Expected = "one 6 3 1 2 2 child done answer of quotes";

    public static IEnumerable<Workflow> Workflows()
    {
        yield return Workflow("smoke-all", Sequence("root",
                Set("s1", "x", 1),
                WriteLine("w1", Expr("'x is ' + x")),
                If("if1", Expr("x == 1"), Set("then", "y", "one"), Set("else", "y", "other")),
                ForEach("each", Expr("[1, 2, 3]"), Set("add", "sum", Expr("sum + currentItem"))),
                While("loop", Expr("i < 3"), Set("inc", "i", Expr("i + 1"))),
                Parallel("par", null,
                    Sequence("b1", Delay("d1", 100), Set("a", "a", 1)),
                    Sequence("b2", Event("e1", Expr("'go-' + input.key")), Set("b", "b", 2))),
                Flowchart("flow",
                    [WriteLine("f1", "start"), Set("f2", "c", 1), Set("f3", "d", 1), Set("f4", "e", Expr("c + d"))],
                    [new("f1", "f2"), new("f1", "f3"), new("f2", "f4"), new("f3", "f4")], ("f4", Gateway.ParallelJoin)),
                Call("svc", "quotes").Capture("quote"),
                Notify("notify", "hello"),
                TestWf.Post("http", "https://partner.example/orders", Expr("input.key")), TestWf.Email("mail", "ops@example.com", "order", "sent"),
                Dispatch("child", "smoke-child", wait: true).Capture("childOut", "Output"),
                Dispatch("fire", "smoke-child", wait: false),
                Publish("ping", Expr("'ping-' + input.key"), "hi"),
                Set("out", "output", Expr("y + ' ' + sum + ' ' + i + ' ' + a + ' ' + b + ' ' + e + ' ' + childOut + ' ' + quote"))),
            ("x", null), ("y", null), ("sum", 0), ("i", 0), ("a", null), ("b", null), ("c", null), ("d", null), ("e", null), ("quote", null), ("childOut", null), ("output", null));
        yield return Workflow("smoke-child", Sequence("root", Delay("d", 50), Set("o", "output", "child done")));
        yield return Workflow("smoke-listener", Sequence("root", Event("hear", Expr("'ping-' + input.key")), Set("o", "output", "heard")));
        yield return Workflow("smoke-wait", Sequence("root", Event("wait", "never"), Set("o", "output", "late")));
        // An All join after a decision. The decision takes True, so nothing live ever arrives from
        // the False branch; the untaken connection is a dead path, so the join hears from both inbound and fires.
        yield return Workflow("smoke-decision-join", Sequence("root",
                Flowchart("flow",
                    [If("decide", true), Set("left", "branch", "left"), Set("right", "branch", "right"), Set("join", "joined", "yes"), Set("after", "after", "yes")],
                    [new("decide", "left", "True"), new("decide", "right", "False"), new("left", "join"), new("right", "join"), new("join", "after")],
                    ("join", Gateway.ParallelJoin)),
                Set("out", "output", Expr("branch + ' ' + joined + ' ' + after"))),
            ("branch", null), ("joined", "no"), ("after", "no"), ("output", null));
        // A run started by a trigger inside a Flowchart begins at the trigger, not at the start node (main's SelectEntryNode).
        yield return Workflow("smoke-flow-trigger", Sequence("root",
                Flowchart("flow", [Set("a", "path", "start"), Event("go", "never"), Set("got", "path", "trigger")], [new("go", "got")]),
                Set("out", "output", Var("path"))),
            ("path", "none"), ("output", null));
        yield return Workflow("http-early", Sequence("root", HttpEndpoint("http-in", "early", respondBeforeCommit: true), Respond("answer", "early"), Event("wait", "never")));
    }

    private static int _failures;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }

    public static async Task<int> RunAsync()
    {
        await HttpOverlapChecks.Run(Check);
        await HttpSurfaceChecks.RunAsync(Check);
        await HttpRouteChecks.RunAsync(Check);
        await HttpTemplateChecks.RunAsync(Check);
        await PortChecks.RunAsync(Check);
        CatalogChecks.Run(Check);
        await IntrinsicChecks.RunAsync(Check);
        await HostExpressionChecks.RunAsync(Check);
        await GraphChecks.RunAsync(Check);
        await OutcomeSelectionChecks.RunAsync(Check);
        var registry = Reference.Registry();
        foreach (var mode in new[] { Modes.Ephemeral, Modes.Balanced, Modes.Durable })
        {
            Console.WriteLine($"every activity, {mode}");
            var store = new InMemoryFixture(1, () => Environment.TickCount64);
            // The host's transport sees each outbound effect with the key its activity put in it.
            var outbound = new List<OutboundSending>();
            var owner = new Owner("n1", 0, store.Store, registry, new Network(), native: new NativeOptions { OnOutbound = outbound.Add });
            await owner.StartAsync();
            var key = new JsonObject { ["key"] = "k-" + mode };
            owner.Worker.Post(new Message("m1", InstanceRef.In(0, "listener"), Kinds.Start, Start: NativeModel.Spec("smoke-listener", mode, key)), fresh: true);
            owner.Worker.Post(new Message("m2", InstanceRef.In(0, "all"), Kinds.Start, Start: NativeModel.Spec("smoke-all", mode, key.DeepClone().AsObject())), fresh: true);
            await owner.PumpAsync();
            await store.PublishAsync(new EventRow("event:go-k-" + mode, "e-go", "null", Environment.TickCount64 + 60_000));
            await owner.PumpAsync(poll: true, until: () => owner.Status("0/all") == InstanceStatus.Finished && owner.Status("0/listener") == InstanceStatus.Finished && store.Instances.Values.Count(i => i.Definition == "smoke-child" && i.Status == InstanceStatus.Finished) == 2 && store.AllMessagesDone, keepPolling: true);
            var state = owner.State("0/all")!;
            Check(state.Variables["output"]?.GetValue<string>() == Expected, $"output is '{state.Variables["output"]}'");
            Check(owner.State("0/listener")!.Variables["output"]?.GetValue<string>() == "heard", "the published event resumed the listener");
            Check(store.Instances.Values.Count(i => i.Definition == "smoke-child" && i.Status == InstanceStatus.Finished) == 2, "two children finished, one waited for, one detached");
            Check(store.Subscriptions.Count == 0 && store.AllMessagesDone, "no subscription and no message left");
            Check(state.Frames.Count == 0 && state.Agenda.Count == 0 && state.Waits.Count == 0, "no frame, work or wait left in the state");
            var http = outbound.SingleOrDefault(o => o.Effect is HttpSendEffect);
            var mail = outbound.SingleOrDefault(o => o.Effect is EmailSendEffect);
            Check(outbound.Count == 2 && http is not null && mail is not null, $"one HTTP request and one email went out ({outbound.Count} outbound effects)");
            if (http is null || mail is null) continue;
            var attempt = mode == Modes.Durable ? 1 : 0;      // Durable commits an External activity's attempt before it runs
            Check(http.Attempt == attempt && mail.Attempt == attempt, $"both ran under attempt {attempt}");
            var httpKey = EffectKey.For(http.Instance, http.Node, http.IterationPath, http.Attempt);
            Check(((HttpSendEffect)http.Effect).Request.Headers[SendHttpRequest.IdempotencyKeyHeader] == httpKey, $"the request's {SendHttpRequest.IdempotencyKeyHeader} is its effect key {httpKey}");
            var mailKey = EffectKey.For(mail.Instance, mail.Node, mail.IterationPath, mail.Attempt);
            Check(((EmailSendEffect)mail.Effect).Mail.MessageId == SendEmail.MessageId(mailKey), $"the email's Message-ID is {SendEmail.MessageId(mailKey)}");
            Check(httpKey != mailKey, "two activations, two keys");
            Check(httpKey == $"{http.Instance.Ref.Id}/{http.Node}/{EffectKey.RootPath}/{attempt}", "the key is instance/node/iteration path/attempt (the owner's shape of 16 November), with the root path for a node no loop encloses");
        }

        await AliasChecks.RunAsync(Check);

        Console.WriteLine("cancel");
        {
            var store = new InMemoryFixture(1, () => Environment.TickCount64);
            var owner = new Owner("n1", 0, store.Store, registry, new Network());
            await owner.StartAsync();
            owner.Worker.Post(new Message("m1", InstanceRef.In(0, "w"), Kinds.Start, Start: NativeModel.Spec("smoke-wait")), fresh: true);
            await owner.PumpAsync();
            Check(store.Subscriptions.Count == 1, "the wait is a subscription");
            await store.Store.AddAsync(new Message("c1", InstanceRef.In(0, "w"), NativeKinds.Cancel, KeepUntil: Environment.TickCount64 + 60_000));
            await owner.PumpAsync(poll: true, until: () => owner.Status("0/w") == InstanceStatus.Cancelled);
            Check(store.Subscriptions.Count == 0, "cancelled: the subscription is gone");
        }

        Console.WriteLine("Flowchart: an All join after a decision");
        foreach (var mode in new[] { Modes.Balanced, Modes.Durable })     // Ephemeral leaves no row to read
        {
            var store = new InMemoryFixture(1, () => Environment.TickCount64);
            var owner = new Owner("n1", 0, store.Store, registry, new Network());
            await owner.StartAsync();
            owner.Worker.Post(new Message("m1", InstanceRef.In(0, "dj"), Kinds.Start, Start: NativeModel.Spec("smoke-decision-join", mode)), fresh: true);
            await owner.PumpAsync(until: () => owner.Status("0/dj") is InstanceStatus.Finished);
            // Before the graph engine the join never fired (output 'left no no'): nothing marked the untaken branch, and the
            // flowchart ended when nothing under it ran. Now the untaken connection is a dead path that reaches the join.
            var output = owner.State("0/dj")?.Variables["output"]?.GetValue<string>();
            Check(output == "left yes yes", $"{mode}: the join fired on one live and one dead arrival: '{output}'");
        }

        Console.WriteLine("Flowchart: a run started by a trigger inside it");
        {
            var store = new InMemoryFixture(1, () => Environment.TickCount64);
            var owner = new Owner("n1", 0, store.Store, registry, new Network());
            await owner.StartAsync();
            owner.Worker.Post(new Message("m1", InstanceRef.In(0, "ft"), Kinds.Start, Start: NativeModel.Spec("smoke-flow-trigger", Modes.Balanced, triggerNode: "go", trigger: JsonValue.Create("hi"))), fresh: true);
            await owner.PumpAsync(until: () => owner.Status("0/ft") is InstanceStatus.Finished);
            var output = owner.State("0/ft")?.Variables["output"]?.GetValue<string>();
            Check(output == "trigger", $"it began at the trigger, which took the delivery: '{output}'");
        }

        await HttpAsync(registry);
        Console.WriteLine(_failures == 0 ? "smoke: all passed" : $"smoke: {_failures} failed");
        return _failures;
    }

    private static HttpRequest Post(string path, object body) => new("POST", path, Values.From(body));

    private static async Task HttpAsync(WorkflowRegistry registry)
    {
        long Now() => Environment.TickCount64;

        Console.WriteLine("HTTP 1 and 5: a request starts the workflow; the response is released after the commit of its turn");
        foreach (var mode in new[] { Modes.Ephemeral, Modes.Balanced })
        {
            var store = new InMemoryFixture(1, Now);
            var network = new Network();
            var owner = new Owner("n1", 0, store.Store, registry, network);
            await owner.StartAsync();
            var rowsAtRelease = -1;
            network.OnAnswer = _ => rowsAtRelease = store.Instances.Count;
            var response = await owner.Http.SendAsync(Post(Reference.HttpPath, new { firstName = "Ada", lastName = "Lovelace" }), owner.Worker, mode, () => owner.PumpAsync());
            Check(response is { StatusCode: 200 } && response.Body?.GetValue<string>() == "Ada Lovelace", $"{mode}: 200 '{response.Body}'");
            Check(mode == Modes.Ephemeral ? store.Instances.Count == 0 && rowsAtRelease == 0 : rowsAtRelease == 1,
                mode == Modes.Ephemeral ? "Ephemeral: nothing written; released at once" : "Balanced: released after the row was committed");
        }
        {
            var store = new InMemoryFixture(1, Now);
            var network = new Network();
            var owner = new Owner("n1", 0, store.Store, registry, network);
            await owner.StartAsync();
            var rowsAtRelease = -1;
            network.OnAnswer = _ => rowsAtRelease = store.Instances.Count;
            var response = await owner.Http.SendAsync(new HttpRequest("POST", "early"), owner.Worker, Modes.Balanced, () => owner.PumpAsync());
            Check(response.StatusCode == 200 && rowsAtRelease == 0, "opt-out: released before the commit of a turn that commits");
        }

        Console.WriteLine("HTTP 2: respond, then continue");
        {
            var store = new InMemoryFixture(1, Now);
            var network = new Network();
            var owner = new Owner("n1", 0, store.Store, registry, network);
            await owner.StartAsync();
            string? id = null;
            network.OnAnswer = reply => id = reply.Key[..reply.Key.IndexOf('#')];
            var response = await owner.Http.SendAsync(Post("orders/respond-continue", new { id = 7 }), owner.Worker, Modes.Balanced, () => owner.PumpAsync(until: () => id is not null));
            Check(response.Body?.GetValue<string>() == "accepted 7", $"answered '{response.Body}'");
            await owner.PumpAsync(until: () => owner.Status(id!) == InstanceStatus.Finished);
            Check(owner.State(id!)!.Variables["output"]?.GetValue<string>() == "shipped 7", "then it ran on and finished");
        }

        Console.WriteLine("HTTP 3: a wait before the response");
        foreach (var path in new[] { "quotes", "slow" })
        {
            var store = new InMemoryFixture(1, Now);
            var network = new Network();
            var owner = new Owner("n1", 0, store.Store, registry, network);
            await owner.StartAsync();
            var released = false;
            network.OnAnswer = _ => released = true;
            var response = await owner.Http.SendAsync(new HttpRequest("POST", path), owner.Worker, Modes.Balanced, () => owner.PumpAsync(until: () => released));
            Check(response.StatusCode == 200, $"{(path == "quotes" ? "a background job" : "a 20 ms Delay")} first; the request waited: '{response.Body}'");
        }

        Console.WriteLine("HTTP 4: a second request resumes the workflow waiting at an HttpEndpoint");
        {
            var store = new InMemoryFixture(1, Now);
            var owner = new Owner("n1", 0, store.Store, registry, new Network());
            await owner.StartAsync();
            var first = await owner.Http.SendAsync(Post("orders", new { id = 42 }), owner.Worker, Modes.Balanced, () => owner.PumpAsync());
            Check(first.Body?.GetValue<string>() == "waiting for approval of 42", $"one node, first: '{first.Body}'");
            var second = await owner.Http.SendAsync(Post("orders/42/approve", new { by = "sam" }), owner.Worker, Modes.Balanced, () => owner.PumpAsync(poll: true));
            Check(second.Body?.GetValue<string>() == "approved 42 by sam", $"one node, second: '{second.Body}'");
            var none = await owner.Http.SendAsync(Post("orders/42/approve", new { by = "sam" }), owner.Worker, Modes.Balanced, () => owner.PumpAsync(poll: true));
            Check(none.StatusCode == 404, "a third request finds nobody waiting: 404");
        }
        {
            var network = new Network();
            var store = new InMemoryFixture(2, Now);
            var (a, b) = (new Owner("A", 0, store.Store, registry, network), new Owner("B", 1, store.Store, registry, network));
            await a.StartAsync();
            await b.StartAsync();
            var first = await a.Http.SendAsync(Post("orders", new { id = 43 }), a.Worker, Modes.Balanced, () => a.PumpAsync());
            var second = await b.Http.SendAsync(Post("orders/43/approve", new { by = "kim" }), b.Worker, Modes.Balanced, async () =>
            {
                await a.PumpAsync(poll: true);      // the owner, on node A, runs the turn and sends the response to node B's address
                await b.PumpAsync();
            });
            Check(first.StatusCode == 200 && second.Body?.GetValue<string>() == "approved 43 by kim" && network.Hops == 1,
                $"two nodes: answered on B by the owner on A, {network.Hops} hop: '{second.Body}'");
        }
        {
            var store = new InMemoryFixture(1, Now);
            var network = new Network();
            var owner = new Owner("n1", 0, store.Store, registry, network);
            await owner.StartAsync();
            await owner.Http.SendAsync(Post("orders", new { id = 44 }), owner.Worker, Modes.Balanced, () => owner.PumpAsync());
            var lost = await owner.Http.SendAsync(Post("orders/44/approve", new { by = "lee" }), owner.Worker, Modes.Balanced, async () =>
            {
                await owner.Worker.PollAsync();
                await owner.Worker.DisposeAsync();       // explicitly stand down before the turn runs
                await owner.Worker.ActivateAsync(owner.Worker.Partition);
                await owner.PumpAsync(poll: true);
            });
            var finished = store.Instances.Values.Single().Status;
            Check(lost.StatusCode == 503 && finished == InstanceStatus.Finished && network.Sent == 2 && network.Answers == 1,
                $"owner lost while the request waits: {lost.StatusCode}; the workflow still finished; its late answer went nowhere");
        }
    }
}
