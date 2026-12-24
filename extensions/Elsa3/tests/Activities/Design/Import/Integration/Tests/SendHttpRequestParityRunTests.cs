using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Spec 1250 SC-006: each Send HTTP Request shape the converter now carries is imported, published and run against a
/// loopback receiver, which records what Elsa 4 sends as Elsa 3.6.3 sent it.
/// </summary>
public sealed class SendHttpRequestParityRunTests
{
    [Theory]
    [InlineData(false, "Failed to connect")]
    [InlineData(true, "Timeout")]
    public async Task Imported_send_with_no_response_completes_and_continues_after_restart(bool timesOut, string expectedOutcome)
    {
        await using var receiver = await Receiver.Start();
        using var refused = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        refused.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var target = timesOut ? receiver.Url + "/no-response" : $"http://{refused.LocalEndPoint}/";

        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true, configureServices: ConfigureTransport);
        var source = JsonNode.Parse(Elsa3ImportHost.Collection("http-expected-codes-done"))!.AsArray()[0]!.DeepClone();
        var root = source["root"]!;
        root["activities"]![0]!["url"]!["expression"]!["value"] = target;
        root["connections"]![0]!["source"]!["port"] = expectedOutcome;
        var published = await ImportPublish(host, source);
        Assert.Equal(timesOut ? TimeSpan.FromSeconds(2) : Timeout.InfiniteTimeSpan, await host.ReadAsync(services =>
        {
            using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient("Elsa.Activities.Http.GuardedSend");
            return Task.FromResult(client.Timeout);
        }));
        Check(await host.RunAsync(published));

        await using var restarted = await host.RestartAsync(configureServices: ConfigureTransport);
        Check(await restarted.RunAsync(published));
        Assert.Equal(timesOut ? 2 : 0, receiver.Requests.Count);

        // The real transport returns before the job's normal 60-second scheduler deadline.
        void ConfigureTransport(IServiceCollection services)
        {
            if (timesOut)
                services.PostConfigure<HttpClientFactoryOptions>("Elsa.Activities.Http.GuardedSend",
                    options => options.HttpClientActions.Add(client => client.Timeout = TimeSpan.FromSeconds(2)));
        }

        void Check(RunState run)
        {
            Completed(run);
            var call = Assert.Single(run.Activities, activity => activity.AuthoredActivityId == "call");
            Assert.Equal(ActivityExecutionStatus.Completed, call.Status);
            Assert.Single(run.Activities, activity => activity.AuthoredActivityId == "after" && activity.Status == ActivityExecutionStatus.Completed);
            Assert.Equal(published.ArtifactId, run.Workflow!.PinnedExecutable.ArtifactId);
            Assert.Equal(published.SourceReferenceId, run.Workflow.PinnedSource?.SourceReferenceId);
        }
    }

    // The conversion turns a one-value literal array into a string, so only the script proves an array of one value.
    [Theory]
    [InlineData(true, "application/json")]
    [InlineData(false, "application/json", "text/plain")]
    [InlineData(true, "application/json", "text/plain")]
    public async Task A_header_with_an_array_of_values_sends_every_value(bool computed, params string[] values)
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var call = Call(receiver.Url + "/plain");
        var map = new JsonObject
        {
            ["Accept"] = new JsonArray(values.Select(value => (JsonNode?)value).ToArray()),
            ["X-Acme-Tenant"] = "north"
        }.ToJsonString();
        call["requestHeaders"] = computed
            ? Script("HttpHeaders", $"return {map};")
            : new JsonObject { ["typeName"] = "HttpHeaders", ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = map } };

        Completed(await host.RunAsync(await ImportPublish(host, Definition(Sequence(call)))));

        var request = Assert.Single(receiver.Requests);
        Assert.Equal(string.Join(", ", values), request.Headers["Accept"]);
        Assert.Equal("north", request.Headers["X-Acme-Tenant"]);
    }

    // #6339: the host refuses these headers, so a fixed one is refused at the import and never reaches a run.
    [Theory]
    [InlineData("literal", "create an http connection that holds the credential")]
    [InlineData("script", "create an http connection that holds the credential")]
    [InlineData("variable", "create an http connection that holds the credential")]
    [InlineData("authorization", "create an http connection that holds the credential")]
    [InlineData("X-Api-Key", "create an http connection that uses the API key scheme")]
    [InlineData("Cookie", "create an http connection that uses the API key scheme")]
    [InlineData("Proxy-Authorization", "set up the proxy and its login on the Elsa 4 host")]
    public async Task A_credential_is_refused_at_the_import_with_guidance(string source, string guidance)
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var call = Call(receiver.Url + "/plain");
        var definition = Definition(Sequence(call));
        switch (source)
        {
            case "literal":
                call["authorization"] = Literal("fixture-inert");
                break;
            case "script":
                call["authorization"] = Script("String", "return 'fixture-' + 'inert';");
                break;
            case "variable":
                call["authorization"] = new JsonObject { ["typeName"] = "String", ["expression"] = new JsonObject { ["type"] = "Variable", ["value"] = new JsonObject { ["id"] = "token-id", ["name"] = "AcmeToken" } } };
                definition["variables"] = new JsonArray(new JsonObject { ["id"] = "token-id", ["name"] = "AcmeToken", ["typeName"] = "String", ["value"] = "fixture-inert" });
                break;
            default:
                call["requestHeaders"] = new JsonObject { ["typeName"] = "HttpHeaders", ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = $$"""{"{{source}}":["fixture-inert"]}""" } };
                break;
        }

        var handle = await host.UploadCollectionJsonAsync(new JsonArray(definition).ToJsonString());
        var (plan, items) = await host.AnalyzeAsync(handle);
        var apply = await host.ApplyAsync(handle, plan, Guid.NewGuid().ToString("N"), Elsa3ImportHost.Required(Assert.Single(items), "sourceVersionId"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, apply.StatusCode);
        var body = apply.Body.ToJsonString();
        Assert.Contains(guidance, body, StringComparison.Ordinal);
        Assert.DoesNotContain("fixture-inert", body, StringComparison.Ordinal);
        Assert.Empty(receiver.Requests);
    }

    // The import cannot know the names a script returns, so the host refuses them before it sends a request.
    [Theory]
    [InlineData("authorization")]
    [InlineData("X-Api-Key")]
    [InlineData("Cookie")]
    [InlineData("Proxy-Authorization")]
    public async Task A_credential_header_from_a_script_is_refused_by_the_host_before_any_request(string header)
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var call = Call(receiver.Url + "/plain");
        call["requestHeaders"] = Script("HttpHeaders", $"return {{ '{header}': 'fixture-inert' }};");

        var run = await host.RunAsync(await ImportPublish(host, Definition(Sequence(call))));

        Assert.Contains("call=Faulted", run.Describe(), StringComparison.Ordinal);
        Assert.Equal("http.request.invalid", run.Workflow?.SubStatus);
        Assert.Empty(receiver.Requests);
    }

    [Theory]
    [InlineData("return { sku: 'ACME-1', qty: 2 };", """{"sku":"ACME-1","qty":2}""")]
    [InlineData("return JSON.stringify({ sku: 'ACME-2' });", """{"sku":"ACME-2"}""")]
    public async Task Object_script_content_with_a_JSON_type_sends_what_Elsa_3s_JSON_writer_sent(string script, string expected)
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var call = Call(receiver.Url + "/plain", "POST");
        call["contentType"] = Literal("application/json");
        call["content"] = Script("Object", script);

        Completed(await host.RunAsync(await ImportPublish(host, Definition(Sequence(call)))));

        var request = Assert.Single(receiver.Requests);
        Assert.Equal(expected, request.Body);
        Assert.StartsWith("application/json", request.ContentType);
    }

    [Fact]
    public async Task Script_text_content_with_a_text_type_is_sent_as_is()
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var call = Call(receiver.Url + "/plain", "POST");
        call["contentType"] = Literal("text/plain");
        call["content"] = Script("Object", "return 'Hello ' + 'Acme';");

        Completed(await host.RunAsync(await ImportPublish(host, Definition(Sequence(call)))));

        var request = Assert.Single(receiver.Requests);
        Assert.Equal("Hello Acme", request.Body);
        Assert.StartsWith("text/plain", request.ContentType);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Liquid_or_String_variable_content_publishes_and_is_sent_as_text(bool liquid)
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var call = Call(receiver.Url + "/plain", "POST");
        call["contentType"] = Literal("text/plain");
        call["content"] = liquid
            ? new JsonObject { ["typeName"] = "Object", ["expression"] = new JsonObject { ["type"] = "Liquid", ["value"] = "Hello {{ Variables.AcmeNote }}" } }
            : new JsonObject { ["typeName"] = "Object", ["expression"] = new JsonObject { ["type"] = "Variable", ["value"] = new JsonObject { ["id"] = "note-id", ["name"] = "AcmeNote" } } };
        var definition = Definition(Sequence(call));
        definition["variables"] = new JsonArray(new JsonObject { ["id"] = "note-id", ["name"] = "AcmeNote", ["typeName"] = "String", ["value"] = "Acme" });

        Completed(await host.RunAsync(await ImportPublish(host, definition)));
        Assert.Equal(liquid ? "Hello Acme" : "Acme", Assert.Single(receiver.Requests).Body);
    }

    [Fact(Skip = "#6664: the run faults with code expression.failed, but the kernel host retains no fault message, so 'not text' cannot be checked.")]
    public async Task Script_object_content_with_a_text_type_faults_before_any_request()
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var call = Call(receiver.Url + "/plain", "POST");
        call["contentType"] = Literal("text/plain");
        call["content"] = Script("Object", "return { sku: 'ACME-1' };");

        var run = await host.RunAsync(await ImportPublish(host, Definition(Sequence(call))));

        Assert.Contains("not text", await host.ReadFaultAsync(run.Workflow!.WorkflowExecutionId) ?? run.Describe());
        Assert.Empty(receiver.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Empty_content_sends_an_empty_body_with_its_content_type(bool literal)
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var call = Call(receiver.Url + "/plain", "POST");
        call["contentType"] = Literal("application/json");
        call["content"] = literal ? Literal("") : Script("String", "return '';");

        Completed(await host.RunAsync(await ImportPublish(host, Definition(Sequence(call)))));

        var request = Assert.Single(receiver.Requests);
        Assert.Equal("", request.Body);
        Assert.StartsWith("application/json", request.ContentType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Null_content_sends_no_body_and_no_content_type(bool literal)
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var call = Call(receiver.Url + "/plain", "POST");
        call["contentType"] = Literal("application/json");
        call["content"] = literal ? Literal(null) : Script("String", "return null;");

        Completed(await host.RunAsync(await ImportPublish(host, Definition(Sequence(call)))));

        var request = Assert.Single(receiver.Requests);
        Assert.Equal("", request.Body);
        Assert.Null(request.ContentType);
    }

    // The receiver writes the body without a Content-Length, so the response is chunked (analysis PR #6313, item 6a).
    // A JSON body under text/plain is parsed too: the accepted, warned difference of FR-014 (Elsa 3 returned the text).
    [Theory]
    [InlineData("/order")]
    [InlineData("/order-as-text")]
    [InlineData("/order-with-byte-order-mark")] // the mark names the encoding and is not part of the text
    public async Task ParsedContent_of_a_JSON_response_is_readable_downstream(string path)
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var fetch = Call(receiver.Url + path, id: "fetch");
        fetch["parsedContent"] = new JsonObject { ["typeName"] = "Object", ["memoryReference"] = new JsonObject { ["id"] = "AcmeOrderResponse" } };
        var echo = Call(receiver.Url + "/plain", "POST", id: "echo");
        echo["contentType"] = Literal("text/plain");
        echo["content"] = Script("String", "return String(getVariable('AcmeOrderResponse').orderId);");
        var definition = Definition(Sequence(fetch, echo));
        definition["variables"] = new JsonArray(new JsonObject { ["id"] = "AcmeOrderResponse", ["name"] = "AcmeOrderResponse", ["typeName"] = "Object" });

        Completed(await host.RunAsync(await ImportPublish(host, definition)));

        Assert.Equal("42", receiver.Requests.Single(request => request.Path == "/plain").Body);
    }

    [Fact]
    public async Task ParsedContent_of_an_empty_response_faults_the_capture_as_the_warning_says()
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var fetch = Call(receiver.Url + "/plain", id: "fetch");
        fetch["parsedContent"] = new JsonObject { ["typeName"] = "Object", ["memoryReference"] = new JsonObject { ["id"] = "AcmeOrderResponse" } };
        var definition = Definition(Sequence(fetch));
        definition["variables"] = new JsonArray(new JsonObject { ["id"] = "AcmeOrderResponse", ["name"] = "AcmeOrderResponse", ["typeName"] = "Object" });

        var run = await host.RunAsync(await ImportPublish(host, definition));

        Assert.False(run.Workflow?.Status == WorkflowExecutionStatus.Completed && run.Activities.All(a => a.Status != ActivityExecutionStatus.Faulted), run.Describe());
    }

    // Decided 2026-12-07: ParsedContent into a String variable is the body as text. A JSON answer gives its text, as in
    // Elsa 3; an empty answer gives the empty text where Elsa 3 gave null, which the warning states.
    [Theory]
    [InlineData("/order", "return getVariable('AcmeBody');", "{\"orderId\":42}")]
    [InlineData("/plain", "return getVariable('AcmeBody') === '' ? 'empty text' : 'other';", "empty text")]
    public async Task ParsedContent_captured_into_a_String_variable_is_the_body_as_text(string path, string reader, string expected)
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var fetch = Call(receiver.Url + path, id: "fetch");
        fetch["parsedContent"] = new JsonObject { ["typeName"] = "Object", ["memoryReference"] = new JsonObject { ["id"] = "AcmeBody" } };
        var echo = Call(receiver.Url + "/echo", "POST", id: "echo");
        echo["contentType"] = Literal("text/plain");
        echo["content"] = Script("String", reader);
        var definition = Definition(Sequence(fetch, echo));
        definition["variables"] = new JsonArray(new JsonObject { ["id"] = "AcmeBody", ["name"] = "AcmeBody", ["typeName"] = "String" });

        Completed(await host.RunAsync(await ImportPublish(host, definition)));

        Assert.Equal(expected, receiver.Requests.Single(request => request.Path == "/echo").Body);
    }

    // Case (c) of the warning: a charset the host does not know fails the activity, where Elsa 3 read the bytes as UTF-8.
    [Fact]
    public async Task ParsedContent_in_a_charset_the_host_does_not_know_fails_the_activity_as_the_warning_says()
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var fetch = Call(receiver.Url + "/unknown-charset", id: "fetch");
        fetch["parsedContent"] = new JsonObject { ["typeName"] = "Object", ["memoryReference"] = new JsonObject { ["id"] = "AcmeBody" } };
        var definition = Definition(Sequence(fetch));
        definition["variables"] = new JsonArray(new JsonObject { ["id"] = "AcmeBody", ["name"] = "AcmeBody", ["typeName"] = "String" });

        var run = await host.RunAsync(await ImportPublish(host, definition));

        // The request itself faults, not something around it.
        Assert.Contains("fetch=Faulted", run.Describe(), StringComparison.Ordinal);
    }

    // #6418: Elsa 3's Result was the live response object, never persisted; a capture nothing uses is dropped.
    [Fact]
    public async Task A_Result_capture_nothing_uses_publishes_and_the_request_runs()
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var fetch = Call(receiver.Url + "/order", id: "fetch");
        fetch["result"] = new JsonObject { ["typeName"] = "HttpResponseMessage", ["memoryReference"] = new JsonObject { ["id"] = "AcmeHttpResponse" } };
        fetch["parsedContent"] = new JsonObject { ["typeName"] = "Object", ["memoryReference"] = new JsonObject { ["id"] = "AcmeOrderResponse" } };
        var echo = Call(receiver.Url + "/plain", "POST", id: "echo");
        echo["contentType"] = Literal("text/plain");
        echo["content"] = Script("String", "return String(getVariable('AcmeOrderResponse').orderId);");
        var definition = Definition(Sequence(fetch, echo));
        definition["variables"] = new JsonArray(
            new JsonObject { ["id"] = "AcmeHttpResponse", ["name"] = "AcmeHttpResponse", ["typeName"] = "Object" },
            new JsonObject { ["id"] = "AcmeOrderResponse", ["name"] = "AcmeOrderResponse", ["typeName"] = "Object" });

        Completed(await host.RunAsync(await ImportPublish(host, definition)));

        Assert.Equal("42", receiver.Requests.Single(request => request.Path == "/plain").Body);
    }

    // Elsa 3 and the Elsa 4 designer class both hold each response header's values as an array, under the name sent.
    [Fact]
    public async Task ResponseHeaders_hold_each_headers_values_as_an_array()
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var fetch = Call(receiver.Url + "/headers", id: "fetch");
        fetch["responseHeaders"] = new JsonObject { ["typeName"] = "Object", ["memoryReference"] = new JsonObject { ["id"] = "AcmeHeaders" } };
        var echo = Call(receiver.Url + "/echo", "POST", id: "echo");
        echo["contentType"] = Literal("text/plain");
        echo["content"] = Script("String", "const headers = getVariable('AcmeHeaders'); return JSON.stringify([headers['X-Acme-Trace'], headers['X-Acme-Tag']]);");
        var definition = Definition(Sequence(fetch, echo));
        definition["variables"] = new JsonArray(new JsonObject { ["id"] = "AcmeHeaders", ["name"] = "AcmeHeaders", ["typeName"] = "Object" });

        Completed(await host.RunAsync(await ImportPublish(host, definition)));

        Assert.Equal("""[["acme-1"],["one","two"]]""", receiver.Requests.Single(request => request.Path == "/echo").Body);
    }

    [Theory]
    [InlineData("Uri")]
    [InlineData("String")]
    [InlineData("Object")]
    public async Task A_script_url_returning_a_string_is_sent_to_that_address(string typeName)
    {
        await using var receiver = await Receiver.Start();
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var call = Call(receiver.Url + "/unused");
        call["url"] = Script(typeName, $"return '{receiver.Url}' + '/orders/' + 'acme-7';");

        Completed(await host.RunAsync(await ImportPublish(host, Definition(Sequence(call)))));

        Assert.Equal("/orders/acme-7", Assert.Single(receiver.Requests).Path);
    }

    [Fact]
    public async Task A_script_url_returning_text_that_is_no_absolute_uri_faults_the_request()
    {
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var call = Call("http://127.0.0.1:9/unused");
        call["url"] = Script("Uri", "return 'not a url';");

        var run = await host.RunAsync(await ImportPublish(host, Definition(Sequence(call))));

        Assert.NotEqual(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        Assert.Contains(run.Activities, activity => activity.Status == ActivityExecutionStatus.Faulted);
    }

    private static async Task<PublishedWorkflow> ImportPublish(Elsa3ImportHost host, JsonNode definition)
    {
        var handle = await host.UploadCollectionJsonAsync(new JsonArray(definition).ToJsonString());
        var (plan, items) = await host.AnalyzeAsync(handle);
        var item = Assert.Single(items);
        var apply = await host.ApplyAsync(handle, plan, Guid.NewGuid().ToString("N"), Elsa3ImportHost.Required(item, "sourceVersionId"));
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        return await host.PublishWorkflowAsync(Elsa3ImportHost.Required(item, "workflowVersionId"));
    }

    private static JsonNode Definition(JsonNode root)
    {
        var definition = JsonNode.Parse(Elsa3ImportHost.Collection("http-expected-codes-done"))!.AsArray()[0]!.DeepClone();
        definition["root"] = root;
        definition["variables"] = new JsonArray();
        return definition;
    }

    private static JsonObject Call(string url, string method = "GET", string id = "call")
    {
        var node = Activity(id, "Elsa.SendHttpRequest");
        node["url"] = new JsonObject { ["typeName"] = "Uri", ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = url } };
        node["method"] = Literal(method);
        return node;
    }

    private static JsonObject Script(string typeName, string script) =>
        new() { ["typeName"] = typeName, ["expression"] = new JsonObject { ["type"] = "JavaScript", ["value"] = script } };

    private static JsonObject Literal(string? text) => new() { ["typeName"] = "String", ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = text } };
    private static JsonObject Activity(string id, string type) => new() { ["id"] = id, ["nodeId"] = id, ["type"] = type, ["version"] = 1 };
    private static JsonObject Sequence(params JsonNode[] children) { var node = Activity("root", "Elsa.Sequence"); node["activities"] = new JsonArray(children); return node; }
    private static void Completed(RunState run) { Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, $"{run.Describe()} ({run.Workflow?.SubStatus})"); Assert.All(run.Activities, a => Assert.NotEqual(ActivityExecutionStatus.Faulted, a.Status)); }

    private sealed record Request(string Path, string Method, string? ContentType, string Body, IReadOnlyDictionary<string, string> Headers);

    private sealed class Receiver(WebApplication app, string url) : IAsyncDisposable
    {
        public string Url { get; } = url;
        public ConcurrentQueue<Request> Requests { get; } = new();

        public static async Task<Receiver> Start()
        {
            var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build(); Receiver? receiver = null;
            app.Run(async context =>
            {
                using var body = new StreamReader(context.Request.Body);
                var headers = context.Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString(), StringComparer.OrdinalIgnoreCase);
                receiver!.Requests.Enqueue(new(context.Request.Path.Value ?? "", context.Request.Method, context.Request.ContentType, await body.ReadToEndAsync(), headers));
                if (context.Request.Path == "/no-response")
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
                    return;
                }
                context.Response.StatusCode = 200;
                if (context.Request.Path == "/headers")
                {
                    context.Response.Headers["X-Acme-Trace"] = "acme-1";
                    context.Response.Headers.Append("X-Acme-Tag", new Microsoft.Extensions.Primitives.StringValues(["one", "two"]));
                }
                if (context.Request.Path == "/unknown-charset")
                {
                    context.Response.ContentType = "text/plain; charset=acme-charset";
                    await context.Response.Body.WriteAsync("acme"u8.ToArray());
                }
                if (context.Request.Path == "/order-with-byte-order-mark")
                {
                    context.Response.ContentType = "application/json";
                    await context.Response.Body.WriteAsync((byte[])[0xEF, 0xBB, 0xBF, .. """{"orderId":42}"""u8]);
                }
                if (context.Request.Path == "/order" || context.Request.Path == "/order-as-text")
                {
                    context.Response.ContentType = context.Request.Path == "/order" ? "application/json" : "text/plain";
                    await context.Response.WriteAsync("""{"orderId":""");
                    await context.Response.Body.FlushAsync();
                    await context.Response.WriteAsync("42}");
                }
            });
            await app.StartAsync();
            receiver = new(app, app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
            return receiver;
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }
}
