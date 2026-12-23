using Elsa.Expressions.JavaScript.Core.Contracts;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.ActorFoundation.Hosting;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Http.Models;
using Elsa.Activities.Scheduling.Activities;
using Elsa.Serialization.Core;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Spec 1257: the activity results Studio offers a workflow to read, which the default host refused, publish and read in
/// the shape the designer activity's result type serializes to on the designer runtime.
/// </summary>
public sealed class ReadableResultsKernelTests
{
    private static class Types
    {
        public const string WriteHttpResponse = Compiled.Types.WriteHttpResponse;
        public const string SendHttpRequest = Compiled.Types.SendHttpRequest;
        public const string Timer = Compiled.Types.Timer;
        public const string Cron = "Elsa.Cron";
        public const string RunJavaScript = Compiled.Types.RunJavaScript;
        public const string HttpEndpoint = Compiled.Types.HttpEndpoint;
    }

    [Theory]
    [InlineData(Types.WriteHttpResponse, "$result", null, "")]
    [InlineData(Types.WriteHttpResponse, "StatusCode", null, "statusCode")]
    [InlineData(Types.WriteHttpResponse, "Headers", "X-Order", "headers", "X-Order")]
    [InlineData(Types.WriteHttpResponse, "Body", null, "body")]
    [InlineData(Types.WriteHttpResponse, "ContentType", null, "contentType")]
    [InlineData(Types.SendHttpRequest, "$result", null, "")]
    [InlineData(Types.SendHttpRequest, "$result", "responseBody", "", "responseBody")]
    [InlineData(Types.SendHttpRequest, "StatusCode", null, "statusCode")]
    [InlineData(Types.Cron, "$result", null, "")]
    [InlineData(Types.Cron, "Result", null, "expression")]
    [InlineData(Types.Timer, "$result", null, "")]
    [InlineData(Types.Timer, "Result", null, "interval")]
    [InlineData(Types.RunJavaScript, "$result", null, "")]
    [InlineData(Types.RunJavaScript, "result", null, "value")]
    [InlineData(Types.HttpEndpoint, "Request", null, "Request")]
    [InlineData(Types.HttpEndpoint, "Request", "path", "Request", "path")]
    [InlineData(Types.HttpEndpoint, "Request", "headers", "Request", "headers")]
    [InlineData(Types.HttpEndpoint, "Request", "headers/Content-Type", "Request", "headers.content-type")]
    [InlineData(Types.HttpEndpoint, "Request", "query", "Request", "query")]
    [InlineData(Types.HttpEndpoint, "Request", "body", "Request", "body")]
    [InlineData(Types.HttpEndpoint, "RouteData", "id", "RouteValues", "id")]
    [InlineData(Types.HttpEndpoint, "ParsedContent", null, "Body")]
    public void A_read_maps_to_the_designer_shapes_path(string type, string projection, string? member, string path, string? picked = null)
    {
        var read = member is null ? Result("text", "producer", projection) : ResultMember("text", "producer", projection, member.Split('/'));
        var producer = type == Types.SendHttpRequest ? SendHttp("producer", Inputs(type)) : Node("producer", type, Inputs(type));
        var executable = Executable(Sequence("root", producer, WriteLine("reader", read)));
        var workflow = type == Types.SendHttpRequest ? MapRegisteredHttp(executable) : MapPrototype(executable);

        Assert.Equal(new Native.ResultBinding("producer", path) { Member = picked is null ? null : new(picked) }, workflow.Nodes["reader"].Inputs["text"]);
        if (type is Types.SendHttpRequest or Types.RunJavaScript)
            Assert.Equal(typeof(Native.RegisteredLeaf), workflow.Nodes["producer"].Type);
        else
            Assert.True(MappingStructureTests.LiteralOf(workflow.Nodes["producer"], "DesignerResult")!.GetValue<bool>());
    }

    [Fact]
    public async Task Write_http_response_reads_as_the_designers_response_instruction()
    {
        var root = Sequence("root", [
            Node("respond", Types.WriteHttpResponse, [Literal("StatusCode", 201, "Int32"), Literal("Headers", new Dictionary<string, string> { ["X-Order"] = "42" }),
                Literal("Body", new { id = 42 })]),
            .. Reads("respond", "$result", "StatusCode", "Headers", "Body", "ContentType")]);

        var output = await RunAsync(root);

        var designer = Designer(new HttpResponseInstruction(201, new Dictionary<string, string[]> { ["X-Order"] = ["42"] },
            JsonSerializer.SerializeToElement(new { id = 42 }), null));
        AssertJson(designer, output["$result"]);
        AssertJson(designer["statusCode"], output["StatusCode"]);
        AssertJson(designer["headers"], output["Headers"]);
        AssertJson(designer["body"], output["Body"]);
        Assert.True(output.ContainsKey("ContentType"));
        Assert.Null(output["ContentType"]);
    }

    [Fact]
    public async Task Write_http_response_with_a_status_below_one_sends_and_reads_200()
    {
        var root = Sequence("root", [Node("respond", Types.WriteHttpResponse, [Literal("StatusCode", 0, "Int32"), Literal("Body", "ok", "String")]),
            .. Reads("respond", "$result")]);
        var workflow = MapPrototype(Executable(root));

        var turn = await NativeTurn.StartAsync(workflow);

        Assert.Equal(200, turn.Output!["$result"]!["statusCode"]!.GetValue<int>());
        Assert.Equal("ok", turn.Output["$result"]!["body"]!.GetValue<string>());
        var response = Assert.Single(turn.Emitted, item => item.Channel == "response").Item;
        Assert.Equal(200, response!["StatusCode"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Send_http_request_reads_its_whole_result_as_the_designers(bool answered)
    {
        var root = Sequence("root", [SendHttp("send", [Literal("Url", "https://partner.example/items/7", "Uri")], requireResponseMembers: true),
            .. Reads("send", "$result", "StatusCode", "ResponseBody")]);
        var workflow = MapRegisteredHttp(Executable(root));
        using var handler = new Answers(answered);
        using var services = HttpServices(handler);
        var model = HttpModel(workflow, services);

        var turn = await (await NativeTurn.StartAsync(model, workflow)).FinishJobsAsync(model);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        var output = turn.Output!.AsObject();
        if (answered)
        {
            var whole = output["$result"]!.AsObject();
            Assert.Equal(["statusCode", "responseBody", "responseHeaders"], whole.Select(member => member.Key));
            Assert.Equal(200, whole["statusCode"]!.GetValue<int>());
            Assert.Equal("ok", whole["responseBody"]!.GetValue<string>());
            Assert.Equal(["text/plain; charset=utf-8"], whole["responseHeaders"]!["Content-Type"]!.AsArray().Select(value => value!.GetValue<string>()));
            Assert.Equal(200, output["StatusCode"]!.GetValue<int>());
            Assert.Equal("ok", output["ResponseBody"]!.GetValue<string>());
        }
        else
        {
            AssertJson(Designer(SendHttpRequestResult.NoResponse), output["$result"]);
            Assert.Null(output["StatusCode"]);
        }
    }

    [Theory]
    [InlineData(null, 60_000)]
    [InlineData("PT2S", 2_000)]
    public async Task Send_http_request_starts_the_registered_worker_with_the_declared_deadline(string? timeout, int milliseconds)
    {
        using var handler = new Answers(true);
        using var services = HttpServices(handler);
        var registration = Assert.Single(HttpSource(services).Activities());
        Assert.Equal(new Elsa.Activities.BackgroundPlacement("Timeout", 60_000, "Timeout"), registration.Descriptor.Background);
        Assert.IsAssignableFrom<Elsa.Activities.IActivity>(registration.Create(services));

        var inputs = new List<RuntimeInputBinding> { Literal("Url", "https://partner.example/items/7", "Uri") };
        if (timeout is not null)
            inputs.Add(Literal("Timeout", timeout, "TimeSpan"));
        var workflow = MapRegisteredHttp(Executable(SendHttp("send", [.. inputs])));
        var model = HttpModel(workflow, services);

        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Single(waiting.Jobs);
        Assert.Equal(NativeTurn.DefaultNow + milliseconds, Assert.Single(waiting.Native.Waits).Value.Job!.Deadline);

        var completed = await waiting.FinishJobsAsync(model);
        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
    }

    [Fact]
    public async Task Send_http_request_that_times_out_reads_the_designers_no_response()
    {
        var root = Sequence("root", [SendHttp("send", [Literal("Url", "https://partner.example/items/7", "Uri")], requireResponseMembers: true),
            .. Reads("send", "$result")]);
        var workflow = MapRegisteredHttp(Executable(root));
        using var handler = new TimesOut();
        using var services = HttpServices(handler);
        var model = HttpModel(workflow, services);

        var turn = await (await NativeTurn.StartAsync(model, workflow)).FinishJobsAsync(model);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        AssertJson(Designer(SendHttpRequestResult.NoResponse), turn.Output!["$result"]);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"responseBody\":null,\"responseHeaders\":null}")]
    [InlineData("{\"statusCode\":null,\"responseHeaders\":null}")]
    [InlineData("{\"statusCode\":null,\"responseBody\":null}")]
    public async Task Send_http_request_rejects_missing_required_response_members(string result)
    {
        var root = Sequence("root", SendHttp("send", [Literal("Url", "https://partner.example/items/7", "Uri")], requireResponseMembers: true));
        var workflow = MapRegisteredHttp(Executable(root));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (_, _) => ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete,
                JsonNode.Parse(result), "Failed"))
        });

        var turn = await (await NativeTurn.StartAsync(model, workflow)).FinishJobsAsync(model);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("hosted.result-missing", turn.SubStatus);
    }

    [Theory]
    [InlineData("Method")]
    [InlineData("ContentType")]
    [InlineData("Connection")]
    public async Task A_saved_http_job_refuses_malformed_text_inputs_before_sending(string input)
    {
        const string url = "https://partner.example/items/7";
        var workflow = MapRegisteredHttp(Executable(SendHttp("send", [Literal("Url", url, "Uri")])));
        var call = new Native.NativeHostedCall(Types.SendHttpRequest, new JsonObject { ["Url"] = url, [input] = 42 },
            "run", "f1", "send", 0, "effect")
        {
            ActivationRegistration = workflow.Nodes["send"].Hosted!.ActivationRegistration
        };
        using var handler = new Answers(true);
        using var services = HttpServices(handler);

        var transition = await new RegisteredLeafInvocation().RunAsync(services, call, CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Fault, transition.Kind);
        Assert.Equal("http.request.invalid", transition.Fault?.Code);
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task Send_http_request_with_a_body_over_the_bound_reads_a_null_response_body()
    {
        var root = Sequence("root", [SendHttp("send", [Literal("Url", "https://partner.example/items/7", "Uri")]),
            .. Reads("send", "$result")]);
        var workflow = MapRegisteredHttp(Executable(root));
        using var handler = new Answers(true, new string('a', Native.NativeHttpOptions.DefaultMaxResponseBytes + 1));
        using var services = HttpServices(handler);
        var model = HttpModel(workflow, services);

        var turn = await (await NativeTurn.StartAsync(model, workflow)).FinishJobsAsync(model);

        var whole = turn.Output!["$result"]!.AsObject();
        Assert.Equal(200, whole["statusCode"]!.GetValue<int>());
        Assert.True(whole.ContainsKey("responseBody"));
        Assert.Null(whole["responseBody"]);
        Assert.NotNull(whole["responseHeaders"]);
    }

    [Theory]
    [InlineData("null", false)]
    [InlineData("42", false)]
    [InlineData("\"partner\"", true)]
    [InlineData("{\"connection\":\"partner\",\"type\":\"HTTP\"}", true)]
    [InlineData("{\"connection\":\"partner\",\"type\":\"smtp\"}", false)]
    public void The_http_module_adapts_only_valid_connection_literals(string json, bool accepted)
    {
        var connection = Literal("Connection", JsonNode.Parse(json));
        var executable = Executable(Sequence("root", SendHttp("send", [connection])));

        if (!accepted)
        {
            var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapRegisteredHttp(executable));
            Assert.Contains("takes a literal Connection reference", refusal.Message, StringComparison.Ordinal);
            return;
        }

        var workflow = MapRegisteredHttp(executable);
        Assert.Equal("partner", MappingStructureTests.LiteralOf(workflow.Nodes["send"], "Connection")!.GetValue<string>());
    }

    [Fact]
    public void The_http_module_requires_a_connection_reference_before_execution()
    {
        var connection = Expression("Connection", "JavaScript", "'partner'", "String");
        var executable = Executable(Sequence("root", SendHttp("send", [connection])));

        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapRegisteredHttp(executable));

        Assert.Contains("takes a literal Connection reference", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pending_native_send_job_resumes_with_the_registered_module()
    {
        const string url = "https://partner.example/items/7";
        var root = Sequence("root", SendHttp("send", [Literal("Url", url, "Uri")]), SetOutput("read", "http", Result("value", "send", "$result")));
        var registered = MapRegisteredHttp(Executable(root));
        var oldSend = Native.TestWf.Http("send", url, "old body", method: "PUT",
            headers: Native.Binding.Literal(new JsonObject { ["X-Pending"] = "before-upgrade" }));
        oldSend.Inputs["DesignerResult"] = true;
        var old = new Native.Workflow(registered.Id, Native.TestWf.Sequence("root", oldSend,
            Native.Wf.SetOutput("read", "http", Native.Binding.Result("send"))), definition: registered.Definition)
        {
            ExecutableSelection = registered.ExecutableSelection
        };

        var pending = await NativeTurn.StartAsync(old);
        Assert.Equal("Kernel.Native.SendHttpRequest", Assert.Single(pending.Native.Frames.Values, frame => frame.Node == "send").ActivityType);
        var job = Assert.Single(pending.Jobs);
        var arguments = JsonNode.Parse(job.Arguments!)!;
        Assert.Equal("old body", (string?)arguments["Inputs"]?["Body"]);
        using var handler = new PendingResponse();
        using var services = HttpServices(handler);

        var finished = await pending.FinishJobsAsync(HttpModel(registered, services));

        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal(200, (int?)finished.Output?["http"]?["statusCode"]);
        Assert.Equal("resumed", (string?)finished.Output?["http"]?["responseBody"]);
        Assert.Equal("PUT", handler.Method);
        Assert.Equal("old body", handler.Body);
        Assert.Equal("text/plain", handler.MediaType);
        Assert.Equal("before-upgrade", handler.PendingHeader);
        Assert.Equal((string?)arguments["EffectKey"], handler.EffectKey);
        Assert.NotEmpty(handler.EffectKey);
    }

    [Fact]
    public async Task Cron_and_timer_read_their_whole_result_as_the_designers()
    {
        var cron = await RunAsync(Sequence("root", [Node("tick", Types.Cron, Inputs(Types.Cron)), .. Reads("tick", "$result", "Result")]));
        var timer = await RunAsync(Sequence("root", [Node("tick", Types.Timer, Inputs(Types.Timer)), .. Reads("tick", "$result", "Result")]));

        AssertJson(Designer(new CronResult("0 * * * * *")), cron["$result"]);
        Assert.Equal("0 * * * * *", cron["Result"]!.GetValue<string>());
        AssertJson(Designer(new TimerResult("00:01:00")), timer["$result"]);
        Assert.Equal("00:01:00", timer["Result"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("{\"total\":7}")]
    [InlineData("null")]     // a returned null: the designer writes { "value": null }
    [InlineData(null)]       // nothing returned: the designer writes {}
    public async Task Run_javascript_reads_its_whole_result_as_the_designers(string? value)
    {
        var root = Sequence("root", [Node("script", Types.RunJavaScript, Inputs(Types.RunJavaScript)), .. Reads("script", "$result", "result")]);
        var result = value is null ? null : JsonNode.Parse(value);

        using var services = ScriptFixtureServices(new Returns(result, returned: value is not null));
        var turn = await NativeTurn.StartAsync(MapRegisteredScript(Executable(root), services), new FixtureNativeOptions
        {
            RunRegisteredLeaf = ScriptFixtureRunner(services)
        });
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        var output = turn.Output!.AsObject();

        var designer = Designer(new Elsa.Activities.Scripting.Activities.RunJavaScriptResult(value is null ? null : JsonDocument.Parse(value).RootElement));
        AssertJson(designer, output["$result"]);
        AssertJson(result, output["result"]);
    }

    [Fact]
    public async Task Http_endpoint_reads_its_request_as_the_designers_request_model()
    {
        const string body = "{ \"amount\": 12 }";
        var root = Sequence("root", [Node("http", Types.HttpEndpoint, [Literal("Path", "orders/{id}", "String"), Literal("SupportedMethods", new[] { "POST" }),
            Literal("CanStartWorkflow", true, "Boolean")]),
            .. Reads("http", "Request"), SetOutput("path", "path", ResultMember("value", "http", "Request", "path")),
            SetOutput("text", "text", ResultMember("value", "http", "Request", "body"))]);
        var workflow = MapPrototype(Executable(root));
        var request = new Native.HttpRequest("POST", "/workflows/orders/42", JsonNode.Parse(body))
        {
            Headers = new Dictionary<string, string> { ["Content-Type"] = "application/json" },
            Query = new Dictionary<string, string> { ["x"] = "1" },
            RouteValues = new Dictionary<string, string> { ["id"] = "42" },
            EndpointPath = "orders/42",
            BodyText = body,
        };

        var turn = await NativeTurn.StartAsync(new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow)), workflow,
            triggerNode: "http", trigger: Native.Values.From(request));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        var designer = Designer(new HttpRequestModel("orders/42", "POST",
            new Dictionary<string, string[]> { ["content-type"] = ["application/json"] }, new Dictionary<string, string[]> { ["x"] = ["1"] },
            body, new Dictionary<string, string> { ["id"] = "42" }));
        AssertJson(designer, turn.Output!["Request"]);
        Assert.Equal("orders/42", turn.Output["path"]!.GetValue<string>());
        Assert.Equal(body, turn.Output["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_http_edge_stamps_the_endpoint_path_and_the_body_text_it_parsed()
    {
        const string body = "{ \"amount\": 12 }";
        var serving = new KernelServing().WithPrototypeHttp();
        await serving.ServeHostWorkflowAsync(new Native.Workflow("orders", Native.PrototypeHttp.HttpEndpoint("start", "orders/{id}")));
        var ingress = new CapturingIngress();
        var handler = new KernelHttpRequestHandler(serving, _ => ValueTask.FromResult<Contract.IIngress>(ingress), _ => ValueTask.FromResult(0L),
            EmbeddedTenant.Bind(PersistenceScope.DefaultValue), "/workflows/http", TimeSpan.FromSeconds(10), maxRequestBodyBytes: 4096);
        var context = new DefaultHttpContext();
        const string path = "/workflows/http/Orders/42/";
        context.Request.Path = path;
        context.Request.Method = "POST";
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body));
        context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = path;
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());

        await handler.HandleAsync(context);

        var start = Assert.IsType<Contract.Target.Start>(ingress.Target);
        var trigger = Find(JsonNode.Parse(start.Spec.Input!), node => node is JsonObject o && o.ContainsKey("EndpointPath"))!;
        Assert.Equal("Orders/42", trigger["EndpointPath"]!.GetValue<string>());
        Assert.Equal("orders/42", Native.DesignerHttpResults.Request(Native.Values.To<Native.HttpRequest>(trigger)!)["path"]!.GetValue<string>());
        Assert.Equal(body, trigger["BodyText"]!.GetValue<string>());
        Assert.Equal(12, trigger["Body"]!["amount"]!.GetValue<int>());
    }

    [Fact]
    public void A_request_the_edge_did_not_stamp_reads_its_path_and_body_as_text()
    {
        // A request stored before spec 1257: the full path without its slashes, and the parsed body written as JSON.
        var model = Native.DesignerHttpResults.Request(new Native.HttpRequest("get", "/orders/42/", JsonNode.Parse("{\"a\": 1}")));

        Assert.Equal("orders/42", model["path"]!.GetValue<string>());
        Assert.Equal("GET", model["method"]!.GetValue<string>());
        Assert.Equal("{\"a\":1}", model["body"]!.GetValue<string>());
        Assert.False(model.ContainsKey("form"));
    }

    [Fact]
    public async Task A_native_activity_without_DesignerResult_keeps_its_native_result()
    {
        // Native-authored workflows read Value, Interval and Expression, as before.
        var workflow = new Native.Workflow("native", Native.TestWf.Sequence("root",
            Native.Wf.Node<Native.Timer>("tick", ("Interval", "00:01:00")),
            Native.Wf.SetOutput("out", "value", new Native.ResultBinding("tick", "Interval"))));

        var turn = await NativeTurn.StartAsync(workflow);

        Assert.Equal("00:01:00", turn.Output!["value"]!.GetValue<string>());
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------

    private static RuntimeInputBinding[] Inputs(string type) => type switch
    {
        Types.WriteHttpResponse => [Literal("StatusCode", 200, "Int32")],
        Types.SendHttpRequest => [Literal("Url", "https://partner.example", "Uri")],
        Types.Cron => [Literal("Expression", "0 * * * * *", "String")],
        Types.Timer => [Literal("Interval", "00:01:00", "String")],
        Types.RunJavaScript => [Literal("Script", "return args;", "String")],
        Types.HttpEndpoint => [Literal("Path", "orders/{id}", "String")],
        _ => [],
    };

    // A workflow output per read, named as the projection.
    private static ExecutableNode[] Reads(string producer, params string[] projections) =>
        [.. projections.Select(projection => SetOutput($"read-{projection}", projection, Result("value", producer, projection)))];

    private static async Task<JsonObject> RunAsync(ExecutableNode root, Native.NativeExecutionOptions? options = null)
    {
        var turn = await NativeTurn.StartAsync(MapPrototype(Executable(root)), options);
        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        return turn.Output!.AsObject();
    }

    // The value as the designer runtime serializes it.
    private static JsonNode Designer<T>(T value) => JsonNode.Parse(JsonConversionContract.SerializeToElement(value).GetRawText())!;

    private static void AssertJson(JsonNode? expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"expected {expected?.ToJsonString() ?? "null"}, read {actual?.ToJsonString() ?? "null"}");

    private sealed class Returns(JsonNode? value, bool returned) : IJavaScriptScriptEvaluator
    {
        public ValueTask<JavaScriptScriptEvaluationResult> EvaluateAsync(JavaScriptScriptEvaluationRequest request) =>
            ValueTask.FromResult(new JavaScriptScriptEvaluationResult(returned ? JsonSerializer.SerializeToElement(value) : null));
    }

    private static JsonNode? Find(JsonNode? node, Func<JsonNode, bool> match) => node switch
    {
        null => null,
        _ when match(node) => node,
        JsonObject o => o.Select(member => Find(member.Value, match)).FirstOrDefault(found => found is not null),
        JsonArray a => a.Select(item => Find(item, match)).FirstOrDefault(found => found is not null),
        // The start's input holds the trigger as JSON text in places.
        JsonValue v when v.TryGetValue<string>(out var text) && text.StartsWith('{') => Find(TryParse(text), match),
        _ => null,
    };

    private static JsonNode? TryParse(string text)
    {
        try { return JsonNode.Parse(text); }
        catch (JsonException) { return null; }
    }

    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    // Holds the request it is given and answers it as a workflow that finished without a response.
    private sealed class CapturingIngress : Contract.IIngress
    {
        public Contract.Target? Target { get; private set; }

        public ValueTask<Contract.Admission> SendAsync(Contract.BoundScope scope, Contract.Target target, string id, string kind, string? payload = null,
            Contract.AddOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<Contract.Reply> RequestAsync(Contract.BoundScope scope, Contract.Target target, string id, string kind, string? payload,
            Contract.AddOptions? add, Contract.RequestOptions request, CancellationToken cancellationToken = default)
        {
            Target = target;
            return ValueTask.FromResult(new Contract.Reply(null, null, Contract.ActorStatus.Finished));
        }

        public ValueTask SetStartAsync(Contract.BoundScope scope, string key, string wait, Contract.StartSpec? spec, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Answers(bool answer, string body = "ok") : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return answer ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) })
                : throw new HttpRequestException("refused");
        }
    }

    private sealed class PendingResponse : HttpMessageHandler
    {
        public string? Method { get; private set; }
        public string? Body { get; private set; }
        public string? PendingHeader { get; private set; }
        public string? MediaType { get; private set; }
        public string? EffectKey { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method.Method;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            MediaType = request.Content.Headers.ContentType?.MediaType;
            PendingHeader = request.Headers.GetValues("X-Pending").Single();
            EffectKey = request.Headers.GetValues("Idempotency-Key").Single();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("resumed") };
        }
    }

    private sealed class TimesOut : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new TaskCanceledException("The client's deadline passed.");
    }
}
