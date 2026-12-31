using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>Route templates (design card 1, option A): starts on the template, waits on the template resolved with their values.</summary>
internal static class HttpTemplateChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        Console.WriteLine("http templates");
        Templates(check);
        Table(check);
        await HostAsync(check);
    }

    private static void Templates(Action<bool, string> check)
    {
        var parsed = HttpRouteTemplate.Parse(" /Orders/{ID}/Cancel/ ");
        check(parsed.Text == "orders/{id}/cancel" && parsed.Shape == "orders/{}/cancel" && parsed.FullyBound &&
              HttpRouteTemplate.Parse("files/{*Path}").Text == "files/{*path}" && HttpRouteTemplate.Parse("reports/{year?}").Shape == "reports/{?}" &&
              HttpRouteTemplate.Parse("/").Segments.Count == 0,
            "a template keeps literals and names in lower case, and its shape drops the names");
        check(new[] { "orders/{id:int}", "orders/{id=1}", "orders/x{id}", "{id?}/x", "{*rest}/x", "a//b", "{id}/{ID}", "orders/{}", "orders/{a-b}", "caf%C3%A9/{id}" }
                .All(template => Refused(() => HttpRouteTemplate.Parse(template))),
            "constraints, defaults, partial segments, percent-escaped literals, optional or catch-all before the end, empty segments and repeated names are refused");
        var cancel = HttpRouteTemplate.Parse("orders/{id}/cancel");
        check(cancel.Resolve(new Dictionary<string, string> { ["ID"] = "A/42" }) == "orders/A%2F42/cancel" &&
              Refused(() => cancel.Resolve(null)) && Refused(() => cancel.Resolve(new Dictionary<string, string> { ["id"] = "" })) &&
              Refused(() => HttpRouteTemplate.Parse("reports/{year?}").Resolve(new Dictionary<string, string> { ["year"] = "2026" })) &&
              Refused(() => cancel.Resolve(new Dictionary<string, string> { ["id"] = ".." })),
            "a wait's template resolves with each value escaped as one segment, and refuses a missing value or an unbound parameter");
        HttpRouteTemplate T(string text) => HttpRouteTemplate.Parse(text);
        check(HttpRouteTemplate.Compare(T("orders/list"), T("orders/{id}")) < 0 && HttpRouteTemplate.Compare(T("orders/{id}"), T("orders/{id?}")) < 0 &&
              HttpRouteTemplate.Compare(T("orders/{id?}"), T("orders/{*rest}")) < 0 && HttpRouteTemplate.Compare(T("orders"), T("orders/{id?}")) < 0,
            "a literal is more specific than a parameter, a parameter than an optional one, an optional one than a catch-all");
        var longPath = new string('x', 600);
        var hashed = HttpRoutes.Key("post", longPath);
        check(HttpRoutes.Key("post", "Orders/42") == "http:POST:orders/42" && hashed.StartsWith("http:POST:#", StringComparison.Ordinal) &&
              HttpRoutes.WaitKey("POST", cancel, new Dictionary<string, string> { ["id"] = "ab3" }) == "http:POST=orders/ab3/cancel" &&
              HttpRoutes.WaitKey("POST", HttpRouteTemplate.Parse("Orders/List"), null) == HttpRoutes.Key("POST", "orders/list") &&
              hashed.Length == "http:POST:#".Length + 64 && hashed == HttpRoutes.Key("POST", "/" + longPath.ToUpperInvariant() + "/") &&
              HttpRoutes.WaitKey("POST", cancel, new Dictionary<string, string> { ["id"] = "aB3" }) != HttpRoutes.WaitKey("POST", cancel, new Dictionary<string, string> { ["id"] = "Ab3" }),
            $"a key past {HttpRoutes.MaxReadableKeyBytes} bytes is the SHA-256 of its normalized path, the same on both sides; a resolved key keeps its values' case and has its own separator, and a template without parameters keys as a literal");
        var request = new HttpRequest("POST", "x") { RouteValues = new Dictionary<string, string> { ["ID"] = "Ab" } };
        var back = Values.To<HttpRequest>(Values.From(request))!;
        check(back.RouteValues["id"] == "Ab" && back.RouteValues.Keys.Single() == "id" && Values.Path(Values.From(request), "RouteValues.id")?.GetValue<string>() == "Ab",
            "a request's route values keep lower-case names and their values' case, and survive a round trip");
    }

    private static void Table(Action<bool, string> check)
    {
        static Workflow Starts(string id, string path, string method = "POST") =>
            Wf.Workflow(id, TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", path, method), PrototypeHttp.Respond("out", id)));
        static Workflow Waits(string id, string path, string start = "begin") =>
            Wf.Workflow(id, TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", start + "/" + id), PrototypeHttp.HttpEndpoint("wait", path, routeValues: Binding.Result("in", "RouteValues"))));

        var shape = Conflict(new WorkflowRegistry().Add(Starts("by-id", "orders/{id}")).Add(Starts("by-key", "Orders/{Key}")));
        check(shape is { Kind: HttpRouteConflict.TwoStarts, Path: "orders/{key}", First: ("by-id", "in"), Second: ("by-key", "in") },
            "two definitions that start on one template shape are refused");
        var mixed = Conflict(new WorkflowRegistry().Add(Waits("waiter", "approve/{id}")).Add(Starts("starter", "approve/{code}")));
        var reversed = Conflict(new WorkflowRegistry().Add(Starts("starter", "approve")).Add(Waits("waiter", "approve")));
        check(mixed is { Kind: HttpRouteConflict.StartAndWait, First: ("waiter", "wait"), Second: ("starter", "in") } && reversed is { Kind: HttpRouteConflict.StartAndWait },
            "a shape that is a start in one definition and a wait in another is refused, whichever comes first");
        var waits = new HttpRoutes(new WorkflowRegistry().Add(Waits("w1", "orders/{id}/cancel")).Add(Waits("w2", "Orders/{ID}/cancel")));
        var named = Conflict(new WorkflowRegistry().Add(Waits("w1", "orders/{id}/cancel")).Add(Waits("w2", "orders/{order}/cancel")));
        check(waits.Routes.Count(route => !route.Start) == 2 && named is { Kind: HttpRouteConflict.TwoWaits, First: ("w1", "wait"), Second: ("w2", "wait") },
            "two waits on one shape are fine when they name their parameters alike; with other names a request could not read both, so they are refused");
        var overlapLiteral = Conflict(new WorkflowRegistry().Add(Waits("by-id", "orders/{id}/cancel"))
            .Add(Wf.Workflow("special", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "begin/special"), PrototypeHttp.HttpEndpoint("wait", "orders/special/cancel")))));
        var overlapShapes = Conflict(new WorkflowRegistry().Add(Waits("by-id", "orders/{id}/cancel")).Add(Waits("by-pair", "{x}/{y}/cancel")));
        var apart = new HttpRoutes(new WorkflowRegistry().Add(Waits("by-id", "orders/{id}/cancel")).Add(Waits("by-ship", "orders/{id}/ship")));
        check(overlapLiteral is { Kind: HttpRouteConflict.TwoWaits } && overlapShapes is { Kind: HttpRouteConflict.TwoWaits } && apart.Routes.Count(r => !r.Start) == 2,
            "waits of different shapes that can match one path are refused unless they read alike; waits that cannot are fine");
        var computed = TemplateRefused(new WorkflowRegistry().Add(Wf.Workflow("computed-values", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "begin"),
            PrototypeHttp.HttpEndpoint("wait", Binding.Expr("'comp/{id}/' + 'go'"), routeValues: Binding.Result("in", "RouteValues"))))));
        check(computed is { } computedRefused && computedRefused.Message.Contains("computed", StringComparison.Ordinal),
            "route values on a path an expression computes are refused when the table is built: the edge never sees that template");
        var noValues = TemplateRefused(new WorkflowRegistry().Add(Wf.Workflow("no-values", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "begin"), PrototypeHttp.HttpEndpoint("wait", "orders/{id}")))));
        check(noValues is { } missing && missing.Message.Contains("no RouteValues", StringComparison.Ordinal),
            "a wait whose literal route has parameters and no RouteValues is refused when the table is built");
        check(TemplateRefused(new WorkflowRegistry().Add(Waits("optional", "orders/{id?}"))) is { } unbound && unbound.Message.Contains("'optional'", StringComparison.Ordinal) &&
              TemplateRefused(new WorkflowRegistry().Add(Starts("constrained", "orders/{id:int}"))) is { } constrained && constrained.Message.Contains("'constrained'", StringComparison.Ordinal),
            "a wait with an optional parameter, or a constrained template, is refused when the table is built, naming the workflow");
        var ordered = new HttpRoutes(new WorkflowRegistry().Add(Starts("all", "orders/{*rest}")).Add(Starts("one", "orders/{id}")).Add(Starts("list", "orders/list")));
        check(ordered.Routes.Select(route => route.Workflow).SequenceEqual(["list", "one", "all"]), "the routes come most specific first");
    }

    private static async Task HostAsync(Action<bool, string> check)
    {
        var registry = new WorkflowRegistry()
            .Add(Wf.Workflow("enrich", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "orders/{id}/enrich"),
                PrototypeHttp.Respond("out", Binding.Expr("'enrich ' + $in.RouteValues.id")))))
            .Add(Wf.Workflow("list", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "items/list", "GET"), PrototypeHttp.Respond("out", "the list"))))
            .Add(Wf.Workflow("item", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "items/{id}", "GET"), PrototypeHttp.Respond("out", Binding.Expr("'item ' + $in.RouteValues.id")))))
            .Add(Wf.Workflow("files", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "files/{*path}", "GET"), PrototypeHttp.Respond("out", Binding.Expr("'file ' + $in.RouteValues.path")))))
            .Add(Wf.Workflow("reports", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "reports/{year?}", "GET"),
                PrototypeHttp.Respond("out", Binding.Expr("'report ' + $in.RouteValues.year")))))
            .Add(Wf.Workflow("ship", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "orders/{id}/ship"), PrototypeHttp.Respond("accepted", Binding.Expr("'shipping ' + $in.RouteValues.id"), 202),
                PrototypeHttp.HttpEndpoint("cancel", "orders/{id}/cancel", routeValues: Binding.Result("in", "RouteValues")),
                PrototypeHttp.Respond("cancelled", Binding.Expr("'cancelled ' + $in.RouteValues.id + ' by ' + $cancel.RouteValues.id")))))
            .Add(Wf.Workflow("computed", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "computed").Capture("order", "Body"),
                PrototypeHttp.Respond("waiting", "waiting"), PrototypeHttp.HttpEndpoint("wait", Binding.Expr("'computed/' + order.id + '/go'")),
                PrototypeHttp.Respond("went", Binding.Expr("'went ' + order.id"))), ("order", null)))
            .Add(Wf.Workflow("shadow-template", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "shadow-begin/{id}"),
                PrototypeHttp.HttpEndpoint("wait", "shadow/{id}/cancel", routeValues: Binding.Result("in", "RouteValues")), PrototypeHttp.Respond("out", "template"))))
            .Add(Wf.Workflow("shadow-computed", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "shadow-computed").Capture("order", "Body"),
                PrototypeHttp.Respond("waiting", "waiting"), PrototypeHttp.HttpEndpoint("wait", Binding.Expr("'shadow/' + order.id + '/cancel'")),
                PrototypeHttp.Respond("out", Binding.Expr("'computed ' + order.id"))), ("order", null)))
            .Add(Wf.Workflow("null-values", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "null-values/{id}"),
                PrototypeHttp.HttpEndpoint("wait", "null-values/{id}/go", routeValues: Binding.Result("in", "Nope")), PrototypeHttp.Respond("out", "never"))))
            .Add(Wf.Workflow("unbound", TestWf.Sequence("main", PrototypeHttp.HttpEndpoint("in", "unbound/{id}"),
                PrototypeHttp.HttpEndpoint("wait", "unbound/{id}/later", routeValues: Binding.Literal(new JsonObject())), PrototypeHttp.Respond("out", "never"))));
        foreach (var mode in new[] { Modes.Ephemeral, Modes.Balanced, Modes.Durable })
        {
            var owner = new Owner("templates", 0, new InMemoryFixture(1, () => Environment.TickCount64).Store, registry, new Network());
            await using var worker = owner.Worker;
            await owner.StartAsync();
            Task<HttpResponse> Send(string method, string path, bool poll = false) =>
                owner.Http.SendAsync(new HttpRequest(method, path), worker, mode, () => owner.PumpAsync(poll: poll));

            var enrich = await Send("POST", "/Orders/42/Enrich");
            check(enrich.Body?.GetValue<string>() == "enrich 42", $"{mode}: a start on a template gets its route value ({enrich.StatusCode} {enrich.Body})");
            var list = await Send("GET", "items/list");
            var item = await Send("GET", "items/7");
            var file = await Send("GET", "files/a/b%20c/d");
            var all = await Send("GET", "reports/2026");
            var none = await Send("GET", "reports");
            check(list.Body?.GetValue<string>() == "the list" && item.Body?.GetValue<string>() == "item 7" && file.Body?.GetValue<string>() == "file a/b c/d" &&
                  all.Body?.GetValue<string>() == "report 2026" && none is { StatusCode: 200 },
                $"{mode}: the most specific template wins, and optional and catch-all parameters take what is there ({list.Body}, {item.Body}, {file.Body}, {all.Body})");

            var first = await Send("POST", "orders/41/ship");
            var second = await Send("POST", "orders/42/ship");
            var shipping = owner.Worker.Instances.Where(i => i.Row?.Definition == "ship").Select(i => i.Id).ToArray();
            var cancelled = await Send("POST", "orders/42/cancel", poll: true);
            var states = shipping.Select(id => owner.Status(id)).ToArray();
            check(first is { StatusCode: 202 } && second is { StatusCode: 202 } && cancelled.Body?.GetValue<string>() == "cancelled 42 by 42" &&
                  states.Count(status => status == InstanceStatus.Finished) == 1 && states.Count(status => status == InstanceStatus.Running) == 1,
                $"{mode}: a wait on orders/{{id}}/cancel resolves with its order's id, so cancelling order 42 resumes only that order ({cancelled.Body}; {string.Join(", ", states)})");
            var other = await Send("POST", "orders/41/cancel", poll: true);
            check(other.Body?.GetValue<string>() == "cancelled 41 by 41" && shipping.All(id => owner.Status(id) == InstanceStatus.Finished),
                $"{mode}: the other order's wait is still there for its own request ({other.Body})");

            var longId = new string('k', 600);
            foreach (var order in new[] { "Ab", "aB", longId }) await Send("POST", $"orders/{order}/ship");
            await Send("POST", "orders/ab3/ship");
            var otherCase = await Send("POST", "orders/AB3/cancel", poll: true);
            var own = await Send("POST", "orders/ab3/cancel", poll: true);
            check(otherCase.StatusCode == 404 && own.Body?.GetValue<string>() == "cancelled ab3 by ab3",
                $"{mode}: a request for another case of a waiting id finds nothing, not even through the literal retry ({otherCase.StatusCode} {otherCase.Body}, {own.Body})");
            var lower = await Send("POST", "orders/aB/cancel", poll: true);
            var upper = await Send("POST", "orders/Ab/cancel", poll: true);
            var hashedWait = await Send("POST", $"orders/{longId}/cancel", poll: true);
            check(lower.Body?.GetValue<string>() == "cancelled aB by aB" && upper.Body?.GetValue<string>() == "cancelled Ab by Ab" &&
                  hashedWait.Body?.GetValue<string>() == $"cancelled {longId} by {longId}",
                $"{mode}: ids that differ only in case wait on two keys, and an id past the readable key length waits on its hash ({lower.Body}, {upper.Body})");

            var answers = new List<string?>();
            foreach (var odd in new[] { "{a b}/", "{ab}" })
            {
                await owner.Http.SendAsync(new HttpRequest("POST", "computed", Wf.Object(("id", odd))), worker, mode, () => owner.PumpAsync());
                answers.Add((await Send("POST", $"computed/{Uri.EscapeDataString(odd)}/go", poll: true)).Body?.GetValue<string>());
            }
            check(answers is ["went {a b}/", "went {ab}"],
                $"{mode}: a wait whose path an expression computes keeps its literal key, braces and all, and the request's decoded path meets it ({string.Join(", ", answers)})");

            var shadowed = new List<string?>();
            foreach (var id in new[] { "Ab", "a b" })
            {
                await owner.Http.SendAsync(new HttpRequest("POST", "shadow-computed", Wf.Object(("id", id))), worker, mode, () => owner.PumpAsync());
                shadowed.Add((await Send("POST", $"shadow/{Uri.EscapeDataString(id)}/cancel", poll: true)).Body?.GetValue<string>());
            }
            check(shadowed is ["computed Ab", "computed a b"],
                $"{mode}: a computed wait that shares a template wait's shape is reached by the edge's literal retry ({string.Join(", ", shadowed)})");

            var dots = await Send("POST", "orders/%2E%2E/cancel");
            var nulled = await Send("POST", "null-values/5");
            check(dots.StatusCode == 404 && nulled.StatusCode == 500,
                $"{mode}: a '..' segment matches no parameter, and route values that come out null fault the wait instead of hanging it ({dots.StatusCode}, {nulled.StatusCode})");

            var unbound = await Send("POST", "unbound/1");
            check(unbound.StatusCode == 500, $"{mode}: a wait whose route has no value for a parameter faults its workflow, and the caller gets 500 ({unbound.StatusCode})");
        }
    }

    private static HttpRouteConflictException? Conflict(WorkflowRegistry registry)
    {
        try { _ = new HttpRoutes(registry); return null; }
        catch (HttpRouteConflictException conflict) { return conflict; }
    }

    private static HttpRouteTemplateException? TemplateRefused(WorkflowRegistry registry)
    {
        try { _ = new HttpRoutes(registry); return null; }
        catch (HttpRouteTemplateException refused) { return refused; }
    }

    private static bool Refused(Action action)
    {
        try { action(); return false; }
        catch (HttpRouteTemplateException) { return true; }
    }
}
