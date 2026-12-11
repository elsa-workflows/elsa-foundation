using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Elsa.ActorFoundation.TestSupport;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Native;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Spec 1258: HTTP Endpoint's request timeout, request size limit, response mode and uploads on the kernel host.</summary>
public sealed class KernelHttpEndpointInputsTests
{
    private const string BasePath = "/workflows/http";

    // ---- mapping -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Each_setting_maps_to_its_native_input()
    {
        var workflow = NativeExecutableMapper.Map(Executable(Endpoint(
            Literal("RequestTimeout", "00:00:01.5000000", "TimeSpan"), Literal("RequestSizeLimit", 2048L, "Int64"),
            Literal("ResponseMode", "Async", "String"), Literal("FileSizeLimit", 1024L, "Int64"),
            Literal("AllowedFileExtensions", new[] { ".txt", " ", " .pdf " }), Literal("BlockedFileExtensions", new[] { ".exe" }),
            Literal("AllowedMimeTypes", new[] { "text/plain" }))));

        var inputs = workflow.Nodes["http"].Inputs;
        Assert.Equal(1500L, Value(inputs, nameof(Native.HttpEndpoint.RequestTimeout)).GetValue<long>());
        Assert.Equal(2048L, Value(inputs, nameof(Native.HttpEndpoint.RequestSizeLimit)).GetValue<long>());
        Assert.True(Value(inputs, nameof(Native.HttpEndpoint.RespondAsync)).GetValue<bool>());
        Assert.Equal(1024L, Value(inputs, nameof(Native.HttpEndpoint.FileSizeLimit)).GetValue<long>());
        Assert.Equal("""[".txt",".pdf"]""", Value(inputs, nameof(Native.HttpEndpoint.AllowedFileExtensions)).ToJsonString());

        var options = Assert.Single(Routes(workflow).Routes).Options;
        Assert.Equal(new HttpRouteOptions(TimeSpan.FromMilliseconds(1500), 2048, true,
            new HttpUploadLimits(1024, [".txt", ".pdf"], [".exe"], ["text/plain"])), options);
    }

    [Theory]
    [InlineData("Sync", false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public void Response_mode_maps_by_name_or_number(object mode, bool async)
    {
        var workflow = NativeExecutableMapper.Map(Executable(Endpoint(Literal("ResponseMode", mode))));

        Assert.Equal(async, Value(workflow.Nodes["http"].Inputs, nameof(Native.HttpEndpoint.RespondAsync)).GetValue<bool>());
    }

    [Fact]
    public void Null_settings_bind_nothing_and_leave_the_host_defaults()
    {
        var workflow = NativeExecutableMapper.Map(Executable(Endpoint(
            Literal("RequestTimeout", null, "TimeSpan"), Literal("RequestSizeLimit", null, "Int64"), Literal("ResponseMode", null, "String"),
            Literal("FileSizeLimit", null, "Int64"), Literal("AllowedFileExtensions", null), Literal("BlockedFileExtensions", null),
            Literal("AllowedMimeTypes", null))));

        var inputs = workflow.Nodes["http"].Inputs;
        Assert.DoesNotContain(inputs.Keys, key => key is "RequestTimeout" or "RequestSizeLimit" or "RespondAsync" or "FileSizeLimit"
            or "AllowedFileExtensions" or "BlockedFileExtensions" or "AllowedMimeTypes");
        Assert.Same(HttpRouteOptions.None, Assert.Single(Routes(workflow).Routes).Options);
    }

    [Theory]
    [InlineData("RequestTimeout", "-00:00:01", "a literal time span")]
    [InlineData("RequestTimeout", "soon", "a literal time span")]
    [InlineData("RequestSizeLimit", -1L, "a literal number of bytes")]
    [InlineData("FileSizeLimit", "1024", "a literal number of bytes")]
    [InlineData("ResponseMode", "Later", "a literal response mode")]
    [InlineData("ResponseMode", 2, "a literal response mode")]
    public void A_value_of_the_wrong_form_is_refused_naming_the_input(string input, object value, string expected)
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() => NativeExecutableMapper.Map(Executable(Endpoint(Literal(input, value)))));

        Assert.Equal((NativeMappingRefusedException.BindingUnsupported, "http", (string?)input), (refused.Code, refused.Node, refused.Input));
        Assert.Contains(expected, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_list_with_an_entry_that_is_not_text_is_refused()
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(Executable(Endpoint(Literal("AllowedMimeTypes", new object[] { "text/plain", 3 })))));

        Assert.Equal("AllowedMimeTypes", refused.Input);
        Assert.Contains("a literal list of text", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("RequestTimeout")]
    [InlineData("RequestSizeLimit")]
    [InlineData("ResponseMode")]
    [InlineData("FileSizeLimit")]
    [InlineData("AllowedFileExtensions")]
    public void A_computed_setting_is_refused_naming_the_input(string input)
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(Executable(Endpoint(Expression(input, "JavaScript", "null", "Object")))));

        Assert.Equal((NativeMappingRefusedException.BindingUnsupported, "http", (string?)input), (refused.Code, refused.Node, refused.Input));
    }

    [Fact]
    public void Files_and_file_read_from_the_endpoint_result()
    {
        var workflow = NativeExecutableMapper.Map(Executable(Sequence("root",
            Node("http", Types.HttpEndpoint, [Literal("Path", "uploads", "String"), Literal("CanStartWorkflow", true, "Boolean")]),
            WriteLine("files", Result("text", "http", "Files")), WriteLine("file", ResultMember("text", "http", "File", "fileName")))));

        Assert.Equal(new Native.ResultBinding("http", "Files"), workflow.Nodes["files"].Inputs["Text"]);
        Assert.Equal(new Native.ResultBinding("http", "File.fileName"), workflow.Nodes["file"].Inputs["Text"]);
    }

    // ---- route table ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Async_on_an_endpoint_that_waits_is_refused()
    {
        var workflow = NativeExecutableMapper.Map(Executable(Sequence("root",
            Node("start", Types.HttpEndpoint, [Literal("Path", "orders", "String"), Literal("CanStartWorkflow", true, "Boolean")]),
            Node("wait", Types.HttpEndpoint, [Literal("Path", "orders/approve", "String"), Literal("ResponseMode", "Async", "String")]))));

        var refused = Assert.Throws<HttpRouteTemplateException>(() => Routes(workflow));

        Assert.Contains("endpoint 'wait'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Set the response mode to Sync.", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Waits_on_one_route_shape_must_agree_on_their_settings()
    {
        static Workflow Waiting(string id, long fileSizeLimit)
        {
            var wait = Wf.HttpEndpoint("wait", "orders/approve");
            wait.Inputs[NativeStartTriggers.Input] = Binding.Literal(false);
            wait.Inputs[nameof(Native.HttpEndpoint.FileSizeLimit)] = Binding.Literal(fileSizeLimit);
            return Wf.Workflow(id, Wf.Sequence("root", Wf.HttpEndpoint("start", id), wait));
        }

        var registry = new WorkflowRegistry().Add(Waiting("first", 10)).Add(Waiting("second", 20));

        var refused = Assert.Throws<HttpRouteConflictException>(() => new HttpRoutes(registry));

        Assert.Equal(HttpRouteConflict.TwoWaits, refused.Kind);
        Assert.Contains("other request settings", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Waits_whose_lists_differ_only_in_case_and_order_agree()
    {
        static Workflow Waiting(string id, params string[] extensions)
        {
            var wait = Wf.HttpEndpoint("wait", "orders/approve");
            wait.Inputs[nameof(Native.HttpEndpoint.AllowedFileExtensions)] = Binding.Literal(new JsonArray([.. extensions.Select(e => (JsonNode)e)]));
            return Wf.Workflow(id, Wf.Sequence("root", Wf.HttpEndpoint("start", id), wait));
        }

        var routes = new HttpRoutes(new WorkflowRegistry().Add(Waiting("first", ".txt", ".pdf")).Add(Waiting("second", ".PDF", ".txt")));

        Assert.Equal(2, routes.Routes.Count(route => !route.Start));
    }

    [Fact]
    public void A_request_timeout_below_a_millisecond_stays_a_deadline()
    {
        var workflow = NativeExecutableMapper.Map(Executable(Endpoint(Literal("RequestTimeout", "00:00:00.0004000", "TimeSpan"))));

        Assert.Equal(TimeSpan.FromMilliseconds(1), Assert.Single(Routes(workflow).Routes).Options.Timeout);
    }

    // ---- edge answers --------------------------------------------------------------------------------------------------

    [Fact]
    public void Uploads_are_checked_in_order_with_the_designer_messages()
    {
        Native.HttpFile[] files = [File("a.txt", "text/plain", 20), File("b.EXE ", "application/octet-stream", 5)];

        Assert.Null(KernelHttpEdge.CheckUploads(HttpUploadLimits.None, files));
        Assert.Null(KernelHttpEdge.CheckUploads(new HttpUploadLimits(10, [".exe"], [], []), null));
        AssertRefused(413, "The maximum file size allowed is 10 bytes.",
            KernelHttpEdge.CheckUploads(new HttpUploadLimits(10, [".pdf"], [], []), files));
        AssertRefused(415, "Only the following file extensions are allowed: .txt",
            KernelHttpEdge.CheckUploads(new HttpUploadLimits(null, [".txt"], [".exe"], []), files));
        AssertRefused(415, "The following file extensions are not allowed: .exe",
            KernelHttpEdge.CheckUploads(new HttpUploadLimits(null, [], [".exe"], []), files));
        AssertRefused(415, "Only the following MIME types are allowed: TEXT/plain",
            KernelHttpEdge.CheckUploads(new HttpUploadLimits(null, [], [], ["TEXT/plain"]), files));
        Assert.Null(KernelHttpEdge.CheckUploads(new HttpUploadLimits(20, [".TXT", ".exe"], [".pdf"], ["text/plain", "application/octet-stream"]), files));
    }

    [Fact]
    public void An_admitted_async_start_is_answered_202_with_its_instance()
    {
        var answer = KernelHttpEdge.Accepted(new Contract.Admission(Contract.AdmissionOutcome.Accepted, new Contract.ActorRef("run-1")));

        Assert.Equal((202, (string?)null), (answer.StatusCode, answer.Body));
        Assert.Equal("run-1", answer.Headers[KernelHttpEdge.WorkflowInstanceIdHeader]);
    }

    [Theory]
    [InlineData(Contract.RefusalReason.RateLimited, 429)]
    [InlineData(Contract.RefusalReason.NodeBusy, 503)]
    [InlineData(Contract.RefusalReason.InboxFull, 503)]
    public void A_refused_async_start_under_pressure_asks_the_caller_to_retry(Contract.RefusalReason reason, int status)
    {
        var answer = KernelHttpEdge.Accepted(new Contract.Admission(Contract.AdmissionOutcome.Refused, Reason: reason, RetryAfter: TimeSpan.FromSeconds(2)));

        Assert.Equal(status, answer.StatusCode);
        Assert.Equal("2", answer.Headers["Retry-After"]);
    }

    [Fact]
    public void A_refused_async_start_answers_404_for_a_changed_publication_and_503_otherwise()
    {
        Assert.Equal(404, KernelHttpEdge.Accepted(new Contract.Admission(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.TargetMismatch)).StatusCode);
        Assert.Equal(503, KernelHttpEdge.Accepted(new Contract.Admission(Contract.AdmissionOutcome.Refused)).StatusCode);
    }

    // ---- the native endpoint -------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_endpoint_result_holds_files_and_the_first_file()
    {
        var workflow = Wf.Workflow("uploads", Wf.Sequence("root", Wf.HttpEndpoint("http", "uploads"),
            Wf.SetOutput("files", "files", Binding.Result("http", "Files")), Wf.SetOutput("file", "file", Binding.Result("http", "File"))));
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow));
        var first = File("a.txt", "text/plain", 3);

        var uploaded = await NativeTurn.StartAsync(model, workflow, triggerNode: "http",
            trigger: Values.From(new Native.HttpRequest("POST", "/uploads", new JsonObject()) { Files = [first, File("b.txt", "text/plain", 4)] }));
        var plain = await NativeTurn.StartAsync(model, workflow, triggerNode: "http",
            trigger: Values.From(new Native.HttpRequest("POST", "/uploads", null)));

        Assert.Equal(2, uploaded.Output!["files"]!.AsArray().Count);
        Assert.True(JsonNode.DeepEquals(Values.From(first), uploaded.Output["file"]));
        Assert.Equal("a.txt", uploaded.Output["file"]!["fileName"]!.GetValue<string>());
        Assert.Empty(plain.Output!["files"]!.AsArray());
        Assert.Null(plain.Output["file"]);
    }

    [Fact]
    public void A_request_without_files_is_stored_as_before()
    {
        Assert.DoesNotContain("Files", Values.From(new Native.HttpRequest("GET", "/orders", null))!.ToJsonString(), StringComparison.Ordinal);
    }

    // ---- the HTTP edge -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_request_timeout_shortens_the_reply_deadline()
    {
        var edge = await EdgeAsync(endpoint => endpoint.Inputs["RequestTimeout"] = Binding.Literal(1_000L));

        var context = await edge.SendAsync("""{"a":1}""", "application/json");

        Assert.Equal(204, context.Response.StatusCode);
        var request = Assert.Single(edge.Ingress.Requests);
        Assert.Equal(Now + 1_000, request.Options.Deadline);
    }

    [Fact]
    public async Task An_enforced_request_timeout_answers_408_when_the_workflow_is_late()
    {
        var edge = await EdgeAsync(endpoint => endpoint.Inputs["RequestTimeout"] = Binding.Literal(50L), enforce: true, hang: true);

        var context = await edge.SendAsync("""{"a":1}""", "application/json").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(408, context.Response.StatusCode);
    }

    [Fact]
    public async Task Settings_above_the_host_limits_keep_the_host_limits()
    {
        var edge = await EdgeAsync(endpoint =>
        {
            endpoint.Inputs["RequestTimeout"] = Binding.Literal(60_000L);
            endpoint.Inputs["RequestSizeLimit"] = Binding.Literal(1_000_000L);
        });

        var large = await edge.SendAsync(new string('x', 64 * 1024 + 1), "text/plain");
        await edge.SendAsync("""{"a":1}""", "application/json");

        Assert.Equal(413, large.Response.StatusCode);
        Assert.Equal(Now + 30_000, Assert.Single(edge.Ingress.Requests).Options.Deadline);
    }

    [Fact]
    public async Task A_published_async_endpoint_is_answered_202()
    {
        var edge = await EdgeAsync(workflow: NativeExecutableMapper.Map(Executable(Endpoint(
            Literal("SupportedMethods", new[] { "POST" }), Literal("ResponseMode", "Async", "String")))));

        var context = await edge.SendAsync("""{"a":1}""", "application/json");

        Assert.Equal(202, context.Response.StatusCode);
        Assert.Single(edge.Ingress.Sends);
        Assert.Empty(edge.Ingress.Requests);
    }

    [Fact]
    public async Task Without_a_request_timeout_the_host_route_timeout_applies()
    {
        var edge = await EdgeAsync();

        await edge.SendAsync("""{"a":1}""", "application/json");

        Assert.Equal(Now + 30_000, Assert.Single(edge.Ingress.Requests).Options.Deadline);
    }

    [Fact]
    public async Task A_body_over_the_request_size_limit_is_refused_before_anything_starts()
    {
        var edge = await EdgeAsync(endpoint => endpoint.Inputs["RequestSizeLimit"] = Binding.Literal(10L));

        var refused = await edge.SendAsync("""{"a":"12345"}""", "application/json");
        var accepted = await edge.SendAsync("""{"a":1}""", "application/json");

        Assert.Equal(413, refused.Response.StatusCode);
        Assert.Equal("the request body is over 10 bytes", Text(refused));
        Assert.Equal(204, accepted.Response.StatusCode);
        Assert.Single(edge.Ingress.Requests);
    }

    [Fact]
    public async Task An_async_start_is_admitted_and_answered_202_without_a_held_reply()
    {
        var edge = await EdgeAsync(endpoint => endpoint.Inputs["RespondAsync"] = Binding.Literal(true));

        var context = await edge.SendAsync("""{"a":1}""", "application/json");

        Assert.Equal(202, context.Response.StatusCode);
        Assert.Equal("run-1", context.Response.Headers[KernelHttpEdge.WorkflowInstanceIdHeader].ToString());
        Assert.Empty(edge.Ingress.Requests);
        var sent = Assert.Single(edge.Ingress.Sends);
        Assert.IsType<Contract.Target.Start>(sent.Target);
        Assert.Equal(Contract.Kinds.Start, sent.Kind);
    }

    [Fact]
    public async Task Uploaded_files_and_fields_reach_the_workflow()
    {
        var edge = await EdgeAsync();
        using var form = new MultipartFormDataContent("upload-boundary")
        {
            { new StringContent("first note"), "note" },
            { Bytes("hello!", "text/plain"), "document", @"C:\docs\hello.txt" },
            { Bytes("bye", null), "extra", "bye.bin" },
        };

        var context = await edge.SendAsync(await form.ReadAsByteArrayAsync(), form.Headers.ContentType!.ToString());

        Assert.Equal(204, context.Response.StatusCode);
        var start = Assert.IsType<Contract.Target.Start>(Assert.Single(edge.Ingress.Requests).Target);
        var input = start.Spec.Input!;
        Assert.Contains("hello.txt", input, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\\docs", input, StringComparison.Ordinal);
        Assert.Contains(Convert.ToBase64String("hello!"u8), input, StringComparison.Ordinal);
        Assert.Contains("application/octet-stream", input, StringComparison.Ordinal);
        Assert.Contains("first note", input, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_form_fields_read_as_parsed_content()
    {
        var read = await KernelHttpRequestFields.ReadMultipartAsync(Encoding.UTF8.GetBytes(
            "--b\r\nContent-Disposition: form-data; name=\"one\"\r\n\r\n1\r\n" +
            "--b\r\nContent-Disposition: form-data; name=\"two\"\r\n\r\n2a\r\n" +
            "--b\r\nContent-Disposition: form-data; name=\"two\"\r\n\r\n2b\r\n" +
            "--b\r\nContent-Disposition: form-data; name=\"empty\"; filename=\"\"\r\n\r\n\r\n" +
            "--b\r\nContent-Disposition: form-data; name=\"blank\"; filename=\"blank.txt\"\r\n\r\n\r\n--b--\r\n"),
            "multipart/form-data; boundary=b", CancellationToken.None);

        var (fields, files) = Assert.NotNull(read);
        Assert.Equal("""{"one":"1","two":["2a","2b"],"empty":""}""", fields.ToJsonString());
        var blank = Assert.Single(files)!;
        Assert.Equal(new Native.HttpFile("blank", "blank.txt", "application/octet-stream", 0, ""), blank);
        Assert.Equal("""{"name":"blank","fileName":"blank.txt","contentType":"application/octet-stream","length":0,"content":""}""",
            Values.From(blank)!.ToJsonString());
    }

    [Fact]
    public async Task An_upload_over_the_file_size_limit_is_refused_before_anything_starts()
    {
        var edge = await EdgeAsync(endpoint => endpoint.Inputs["FileSizeLimit"] = Binding.Literal(3L));
        using var form = new MultipartFormDataContent("upload-boundary") { { Bytes("hello!", "text/plain"), "document", "hello.txt" } };

        var context = await edge.SendAsync(await form.ReadAsByteArrayAsync(), form.Headers.ContentType!.ToString());

        Assert.Equal(413, context.Response.StatusCode);
        Assert.Equal("application/json", context.Response.ContentType);
        Assert.Equal("The maximum file size allowed is 3 bytes.", JsonNode.Parse(Text(context))!["message"]!.GetValue<string>());
        Assert.Empty(edge.Ingress.Requests);
    }

    [Fact]
    public async Task An_upload_with_a_refused_extension_is_answered_415()
    {
        var edge = await EdgeAsync(endpoint => endpoint.Inputs["BlockedFileExtensions"] = Binding.Literal(new JsonArray(".exe")));
        using var form = new MultipartFormDataContent("upload-boundary") { { Bytes("MZ", null), "tool", "setup.EXE" } };

        var context = await edge.SendAsync(await form.ReadAsByteArrayAsync(), form.Headers.ContentType!.ToString());

        Assert.Equal(415, context.Response.StatusCode);
        Assert.Equal("The following file extensions are not allowed: .exe", JsonNode.Parse(Text(context))!["message"]!.GetValue<string>());
        Assert.Empty(edge.Ingress.Requests);
    }

    [Fact]
    public async Task An_upload_too_large_for_a_workflow_message_is_answered_413()
    {
        // 12 MiB is within the host's body limit, but Base64 makes the start input larger than a workflow message holds.
        var edge = await EdgeAsync(maxRequestBodyBytes: 32L * 1024 * 1024);
        using var form = new MultipartFormDataContent("upload-boundary") { { new ByteArrayContent(new byte[12 * 1024 * 1024]), "document", "big.bin" } };

        var context = await edge.SendAsync(await form.ReadAsByteArrayAsync(), form.Headers.ContentType!.ToString());

        Assert.Equal(413, context.Response.StatusCode);
        Assert.Contains("workflow message", Text(context), StringComparison.Ordinal);
        Assert.Empty(edge.Ingress.Requests);
    }

    [Fact]
    public async Task A_malformed_multipart_body_is_answered_400()
    {
        var edge = await EdgeAsync();

        var context = await edge.SendAsync("--b\r\nContent-Type: text/plain\r\n\r\nabc\r\n--b--\r\n", "multipart/form-data; boundary=b");

        Assert.Equal(400, context.Response.StatusCode);
        Assert.Empty(edge.Ingress.Requests);
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------

    private const long Now = 1_000;

    private static ExecutableNode Endpoint(params RuntimeInputBinding[] inputs) =>
        Node("http", Types.HttpEndpoint, [Literal("Path", "uploads", "String"), Literal("CanStartWorkflow", true, "Boolean"), .. inputs]);

    private static HttpRoutes Routes(Workflow workflow) => new(new WorkflowRegistry().Add(workflow));

    private static JsonNode Value(IReadOnlyDictionary<string, Binding> inputs, string input) =>
        Assert.IsType<LiteralBinding>(inputs[input]).Value!;

    private static Native.HttpFile File(string fileName, string contentType, long length) => new("file", fileName, contentType, length, "");

    private static void AssertRefused(int status, string message, KernelHttpAnswer? answer)
    {
        Assert.NotNull(answer);
        Assert.Equal((status, "application/json"), (answer.StatusCode, answer.ContentType));
        Assert.Equal(message, JsonNode.Parse(answer.Body!)!["message"]!.GetValue<string>());
    }

    private static ByteArrayContent Bytes(string text, string? contentType)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
        if (contentType is not null) content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return content;
    }

    private static string Text(HttpContext context)
    {
        context.Response.Body.Position = 0;
        return new StreamReader(context.Response.Body).ReadToEnd();
    }

    private static async Task<Edge> EdgeAsync(Action<Node>? configure = null, Workflow? workflow = null, bool enforce = false, bool hang = false,
        long maxRequestBodyBytes = 64 * 1024)
    {
        if (workflow is null)
        {
            var endpoint = Wf.HttpEndpoint("http", "uploads");
            configure?.Invoke(endpoint);
            workflow = Wf.Workflow("uploads", Wf.Sequence("root", endpoint));
        }
        var serving = new KernelServing();
        await serving.ServeHostWorkflowAsync(workflow);
        var ingress = new RecordingIngress { Hang = hang };
        var handler = new KernelHttpRequestHandler(serving, _ => ValueTask.FromResult<Contract.IIngress>(ingress), _ => ValueTask.FromResult(Now),
            ContractScopes.Bind("kernel-http-inputs"), BasePath, TimeSpan.FromSeconds(30), maxRequestBodyBytes, enforceRequestTimeout: enforce);
        return new(handler, ingress);
    }

    private sealed record Edge(KernelHttpRequestHandler Handler, RecordingIngress Ingress)
    {
        public Task<HttpContext> SendAsync(string body, string contentType) => SendAsync(Encoding.UTF8.GetBytes(body), contentType);

        public async Task<HttpContext> SendAsync(byte[] body, string contentType)
        {
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = BasePath + "/uploads";
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = BasePath + "/uploads";
            context.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
            context.Request.ContentType = contentType;
            context.Request.ContentLength = body.Length;
            context.Request.Body = new MemoryStream(body);
            context.Response.Body = new MemoryStream();
            await Handler.HandleAsync(context);
            return context;
        }
    }

    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    private sealed class RecordingIngress : Contract.IIngress
    {
        public List<(Contract.Target Target, string Kind, Contract.RequestOptions Options)> Requests { get; } = [];
        public List<(Contract.Target Target, string Kind)> Sends { get; } = [];
        public bool Hang { get; init; }

        public ValueTask<Contract.Admission> SendAsync(Contract.BoundScope scope, Contract.Target target, string id, string kind,
            string? payload = null, Contract.AddOptions? options = null, CancellationToken cancellationToken = default)
        {
            Sends.Add((target, kind));
            return ValueTask.FromResult(new Contract.Admission(Contract.AdmissionOutcome.Accepted, new Contract.ActorRef("run-1")));
        }

        public async ValueTask<Contract.Reply> RequestAsync(Contract.BoundScope scope, Contract.Target target, string id, string kind,
            string? payload, Contract.AddOptions? add, Contract.RequestOptions request, CancellationToken cancellationToken = default)
        {
            Requests.Add((target, kind, request));
            if (Hang) await Task.Delay(Timeout.Infinite, cancellationToken);
            return new Contract.Reply(null, null);
        }

        public ValueTask SetStartAsync(Contract.BoundScope scope, string key, string wait, Contract.StartSpec? spec,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
