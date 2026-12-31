using Elsa.Workflows.Engine.Serving;
using Elsa.Activities.Http.Receiving;
using Elsa.Activities.Http.Responding;
using Elsa.Activities.Http.Sending;
using Elsa.Expressions.JavaScript.Core.Contracts;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Activities.Scheduling.Activities;
using Elsa.Serialization.Core;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using ActorCore = Elsa.Actors.Core;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// Spec 1257: the activity results Studio offers a workflow to read, which the default host refused, publish and read in
/// the shape the designer activity's result type serializes to on the designer runtime.
/// </summary>
public sealed class ReadableResultsEngineTests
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
    [InlineData(Types.HttpEndpoint, "Request", null, "request")]
    [InlineData(Types.HttpEndpoint, "Request", "path", "request", "path")]
    [InlineData(Types.HttpEndpoint, "Request", "headers", "request", "headers")]
    [InlineData(Types.HttpEndpoint, "Request", "headers/Content-Type", "request", "headers.content-type")]
    [InlineData(Types.HttpEndpoint, "Request", "query", "request", "query")]
    [InlineData(Types.HttpEndpoint, "Request", "body", "request", "body")]
    [InlineData(Types.HttpEndpoint, "RouteData", "id", "routeData", "id")]
    [InlineData(Types.HttpEndpoint, "ParsedContent", null, "parsedContent")]
    public void A_read_maps_to_the_designer_shapes_path(string type, string projection, string? member, string path, string? picked = null)
    {
        var read = member is null ? Result("text", "producer", projection) : ResultMember("text", "producer", projection, member.Split('/'));
        var producer = type == Types.SendHttpRequest ? SendHttp("producer", Inputs(type)) : Node("producer", type, Inputs(type));
        var executable = Executable(Sequence("root", producer, WriteLine("reader", read)));
        var workflow = type == Types.SendHttpRequest ? MapRegisteredHttp(executable) : MapShipped(executable);

        Assert.Equal(new Native.ResultBinding("producer", path) { Member = picked is null ? null : new(picked) }, workflow.Nodes["reader"].Inputs["text"]);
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
        var workflow = MapShipped(Executable(root));

        var turn = await NativeTurn.StartAsync(workflow);

        Assert.Equal(200, turn.Output!["$result"]!["statusCode"]!.GetValue<int>());
        Assert.Equal("ok", turn.Output["$result"]!["body"]!.GetValue<string>());
        var response = Assert.Single(turn.Emitted, item => item.Channel == "response").Item;
        Assert.Equal(200, response!["statusCode"]!.GetValue<int>());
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

        Assert.True(turn.Status == ActorCore.ActorStatus.Finished, turn.Output?.ToJsonString());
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
    public async Task Send_http_request_starts_the_registered_worker_with_the_declared_time_limit(string? timeout, int milliseconds)
    {
        using var handler = new Answers(true);
        using var services = HttpServices(handler);
        var registration = SendHttpRegistration(services);
        Assert.Equal(new Elsa.Activities.BackgroundPlacement("Timeout", 60_000, "Timeout") { TimeoutFaultInput = "FailWhenRequestFails" }, registration.Descriptor.Background);
        Assert.IsAssignableFrom<Elsa.Activities.IActivity>(registration.Create(services));

        var inputs = new List<RuntimeInputBinding> { Literal("Url", "https://partner.example/items/7", "Uri") };
        if (timeout is not null)
            inputs.Add(Literal("Timeout", timeout, "TimeSpan"));
        var workflow = MapRegisteredHttp(Executable(SendHttp("send", [.. inputs])));
        var model = HttpModel(workflow, services);

        var waiting = await NativeTurn.StartAsync(model, workflow);
        var arguments = JsonSerializer.Deserialize<Native.BackgroundArgs>(Assert.Single(waiting.Jobs).Arguments!)!;
        Assert.Equal(milliseconds, arguments.TimeLimit);

        var completed = await waiting.FinishJobsAsync(model);
        Assert.Equal(ActorCore.ActorStatus.Finished, completed.Status);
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

        Assert.True(turn.Status == ActorCore.ActorStatus.Finished, turn.Output?.ToJsonString());
        AssertJson(Designer(SendHttpRequestResult.NoResponse), turn.Output!["$result"]);
    }

    [Fact]
    public async Task Send_http_request_that_fails_when_the_request_fails_faults_at_the_time_limit()
    {
        var workflow = MapRegisteredHttp(Executable(SendHttp("send", [Literal("Url", "https://partner.example/items/7", "Uri"),
            Literal("Timeout", "PT0.1S", "TimeSpan"), Literal("FailWhenRequestFails", true, "Boolean")])));
        using var handler = new NeverAnswers();
        using var services = HttpServices(handler);
        var model = HttpModel(workflow, services);

        var turn = await (await NativeTurn.StartAsync(model, workflow)).FinishJobsAsync(model);

        Assert.Equal(ActorCore.ActorStatus.Faulted, turn.Status);
        // The time limit of the engine and that of the activity itself are the same, so either can end it.
        Assert.Contains(turn.SubStatus, new[] { "job", "http.request.failed" });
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

        Assert.Equal(ActorCore.ActorStatus.Faulted, turn.Status);
        Assert.Equal("hosted.result-missing", turn.SubStatus);
    }

    [Theory]
    [InlineData("Method", "hosted.input-invalid")]
    [InlineData("ContentType", "hosted.input-invalid")]
    [InlineData("Connection", "hosted.input-invalid")]
    [InlineData("ExpectedStatusCodes", "http.request.invalid")]
    public async Task A_saved_http_job_refuses_malformed_inputs_before_sending(string input, string code)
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
        Assert.Equal(code, transition.Fault?.Code);
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task Send_http_request_with_a_body_over_the_bound_reads_a_null_response_body()
    {
        var root = Sequence("root", [SendHttp("send", [Literal("Url", "https://partner.example/items/7", "Uri")]),
            .. Reads("send", "$result")]);
        var workflow = MapRegisteredHttp(Executable(root));
        using var handler = new Answers(true, new string('a', 256 * 1_024 + 1));
        using var services = HttpServices(handler);
        var model = HttpModel(workflow, services);

        var turn = await (await NativeTurn.StartAsync(model, workflow)).FinishJobsAsync(model);

        var whole = turn.Output!["$result"]!.AsObject();
        Assert.Equal(200, whole["statusCode"]!.GetValue<int>());
        Assert.True(whole.ContainsKey("responseBody"));
        Assert.Null(whole["responseBody"]);
        Assert.NotNull(whole["responseHeaders"]);
    }

    [Fact]
    public async Task Send_http_sends_the_request_its_inputs_bind()
    {
        var workflow = MapRegisteredHttp(Executable(SendHttp("send",
        [
            Literal("Url", "https://partner.example/items/7", "Uri"), Literal("Method", "PUT", "String"), Literal("Content", "body", "String"),
            Literal("RequestHeaders", new JsonObject { ["X-One"] = "one", ["X-Many"] = new JsonArray("first", "second") })
        ])));
        using var handler = new RecordedRequest();
        using var services = HttpServices(handler);

        var pending = await NativeTurn.StartAsync(workflow);
        var arguments = JsonNode.Parse(Assert.Single(pending.Jobs).Arguments!)!;
        var finished = await pending.FinishJobsAsync(HttpModel(workflow, services));

        Assert.Equal(ActorCore.ActorStatus.Finished, finished.Status);
        Assert.Equal(("PUT", "body", "text/plain"), (handler.Method, handler.Body, handler.MediaType));
        Assert.Equal(["one"], handler.Headers["X-One"]);
        Assert.Equal(["first", "second"], handler.Headers["X-Many"]);
        Assert.Equal([(string)arguments["EffectKey"]!], handler.Headers["Idempotency-Key"]);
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
        Assert.Equal(ActorCore.ActorStatus.Finished, turn.Status);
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
        var workflow = MapShipped(Executable(root));
        var request = new JsonObject
        {
            ["method"] = "POST",
            ["path"] = "/workflows/orders/42",
            ["body"] = JsonNode.Parse(body),
            ["headers"] = new JsonObject { ["Content-Type"] = "application/json" },
            ["query"] = new JsonObject { ["x"] = "1" },
            ["routeValues"] = new JsonObject { ["id"] = "42" },
            ["endpointPath"] = "orders/42",
            ["bodyText"] = body
        };

        var turn = await NativeTurn.StartAsync(new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions()), workflow,
            triggerNode: "http", trigger: request);

        Assert.True(turn.Status == ActorCore.ActorStatus.Finished, turn.Output?.ToJsonString());
        var designer = Designer(new HttpRequestModel("orders/42", "POST",
            new Dictionary<string, string[]> { ["content-type"] = ["application/json"] }, new Dictionary<string, string[]> { ["x"] = ["1"] },
            body, new Dictionary<string, string> { ["id"] = "42" }));
        AssertJson(designer, turn.Output!["Request"]);
        Assert.Equal("orders/42", turn.Output["path"]!.GetValue<string>());
        Assert.Equal(body, turn.Output["text"]!.GetValue<string>());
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
        var turn = await NativeTurn.StartAsync(MapShipped(Executable(root)), options);
        Assert.True(turn.Status == ActorCore.ActorStatus.Finished, turn.Output?.ToJsonString());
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

    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    // Holds the request it is given and answers it as a workflow that finished without a response.
    private sealed class CapturingIngress : ActorCore.IIngress
    {
        public ActorCore.Target? Target { get; private set; }

        public ValueTask<ActorCore.Admission> SendAsync(ActorCore.BoundScope scope, ActorCore.Target target, string id, string kind, string? payload = null,
            ActorCore.AddOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ActorCore.Reply> RequestAsync(ActorCore.BoundScope scope, ActorCore.Target target, string id, string kind, string? payload,
            ActorCore.AddOptions? add, ActorCore.RequestOptions request, CancellationToken cancellationToken = default)
        {
            Target = target;
            return ValueTask.FromResult(new ActorCore.Reply(null, null, ActorCore.ActorStatus.Finished));
        }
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

    private sealed class RecordedRequest : HttpMessageHandler
    {
        public string? Method { get; private set; }
        public string? Body { get; private set; }
        public string? MediaType { get; private set; }
        public Dictionary<string, string[]> Headers { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method.Method;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            MediaType = request.Content.Headers.ContentType?.MediaType;
            foreach (var (name, values) in request.Headers) Headers[name] = values.ToArray();
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class NeverAnswers : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException();
        }
    }

    private sealed class TimesOut : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new TaskCanceledException("The client's deadline passed.");
    }
}
