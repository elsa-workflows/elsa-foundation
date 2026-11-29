using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Http.Models;
using Elsa.Activities.Testing;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Elsa.Activities.Http.Tests;

/// <summary>
/// Spec 1247: the middleware reads a multipart upload into form fields and file values, keeps no raw body, and refuses an
/// upload outside the endpoint's limits before any dispatch, with Elsa 3's status codes and messages.
/// </summary>
public sealed partial class HttpEndpointMiddlewareTests
{
    [Fact]
    public async Task MultipartUpload_IsDispatchedAsFilesAndFields_WithoutTheRawBody()
    {
        var router = new RecordingStimulusRouter(StimulusStartOutcome.Started("binding-1", "artifact-1", "wf-exec-1"));
        var store = await StoreWith(Binding("artifact-1", "upload", "POST"));
        var middleware = Middleware(router, store, "upload");
        var context = await MultipartContext("/workflows/http/upload",
            ("mock-data-xml", "dir/mock-data.xml", "application/xml", "<note/>"),
            ("mock-data-txt", "mock-data.txt", "text/plain", "SOME PLAIN TEXT MOCK DATA"));

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        Assert.Equal(StatusCodes.Status202Accepted, context.Response.StatusCode);
        var input = Assert.Single(router.Requests).Input!.Value;
        Assert.False(input.TryGetProperty("body", out var body) && body.ValueKind != JsonValueKind.Null);
        Assert.Equal("Bob", input.GetProperty("form").GetProperty("owner")[0].GetString());
        var model = input.Deserialize<HttpRequestModel>(Elsa.Serialization.Core.JsonBaseline.Options)!;
        Assert.Collection(model.Files!,
            file =>
            {
                Assert.Equal("mock-data-xml", file.Name);
                Assert.Equal("mock-data.xml", file.FileName);
                Assert.Equal("application/xml", file.ContentType);
                Assert.Equal(7, file.Length);
                Assert.Equal("<note/>", Encoding.UTF8.GetString(file.GetBytes()));
            },
            file =>
            {
                Assert.Equal("mock-data-txt", file.Name);
                Assert.Equal("SOME PLAIN TEXT MOCK DATA", Encoding.UTF8.GetString(file.GetBytes()));
            });
    }

    [Fact]
    public async Task UrlEncodedForm_KeepsItsBody_AndGainsItsFields()
    {
        var router = new RecordingStimulusRouter(StimulusStartOutcome.Started("binding-1", "artifact-1", "wf-exec-1"));
        var store = await StoreWith(Binding("artifact-1", "form", "POST"));
        var middleware = Middleware(router, store, "form");
        var context = NewContext("/workflows/http/form", "POST", body: "a=1&b=2&b=3", contentType: "application/x-www-form-urlencoded");

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        var input = Assert.Single(router.Requests).Input!.Value;
        Assert.Equal("a=1&b=2&b=3", input.GetProperty("body").GetString());
        var form = input.GetProperty("form");
        Assert.Equal("1", form.GetProperty("a")[0].GetString());
        Assert.Equal(["2", "3"], form.GetProperty("b").EnumerateArray().Select(value => value.GetString()));
    }

    [Fact]
    public async Task RequestWithoutFormContent_SerializesNoFormOrFiles()
    {
        var router = new RecordingStimulusRouter(StimulusStartOutcome.Started("binding-1", "artifact-1", "wf-exec-1"));
        var store = await StoreWith(Binding("artifact-1", "json", "POST"));
        var middleware = Middleware(router, store, "json");
        var context = NewContext("/workflows/http/json", "POST", body: """{"id":1}""", contentType: "application/json");

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        var input = Assert.Single(router.Requests).Input!.Value;
        Assert.False(input.TryGetProperty("form", out _));
        Assert.False(input.TryGetProperty("files", out _));
    }

    [Fact]
    public async Task MalformedMultipart_IsRejectedWith400_BeforeAnyDispatch()
    {
        var router = new RecordingStimulusRouter(StimulusStartOutcome.Started("binding-1", "artifact-1", "wf-exec-1"));
        var store = await StoreWith(Binding("artifact-1", "upload", "POST"));
        var middleware = Middleware(router, store, "upload");
        var context = NewContext("/workflows/http/upload", "POST", body: "--x\r\nnot a part",
            contentType: "multipart/form-data; boundary=x");

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        Assert.Empty(router.Requests);
    }

    public static TheoryData<HttpEndpointUploadLimits, int, string> Rejections => new()
    {
        { HttpEndpointUploadLimits.From(10, null, null, null), 413, "The maximum file size allowed is 10 bytes." },
        { HttpEndpointUploadLimits.From(null, [".txt"], null, null), 415, "Only the following file extensions are allowed: .txt" },
        { HttpEndpointUploadLimits.From(null, null, [".XML"], null), 415, "The following file extensions are not allowed: .XML" },
        { HttpEndpointUploadLimits.From(null, null, null, ["text/plain"]), 415, "Only the following MIME types are allowed: text/plain" },
        // Elsa 3's order: the size check answers first.
        { HttpEndpointUploadLimits.From(10, [".txt"], null, ["text/plain"]), 413, "The maximum file size allowed is 10 bytes." }
    };

    [Theory]
    [MemberData(nameof(Rejections))]
    public async Task UploadOutsideTheLimits_IsRejectedWithElsa3sResponse_BeforeAnyDispatch(
        HttpEndpointUploadLimits limits, int status, string message)
    {
        var router = new RecordingStimulusRouter(StimulusStartOutcome.Started("binding-1", "artifact-1", "wf-exec-1"));
        var store = await StoreWith(Binding("artifact-1", "upload", "POST", upload: limits));
        var middleware = Middleware(router, store, "upload");
        var context = await MultipartContext("/workflows/http/upload",
            ("doc", "note.xml", "application/xml", "<note>twenty bytes</note>"));

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        Assert.Equal(status, context.Response.StatusCode);
        Assert.Equal(message, JsonDocument.Parse(await ReadResponse(context)).RootElement.GetProperty("message").GetString());
        Assert.Empty(router.Requests);
    }

    [Fact]
    public async Task UploadInsideTheLimits_IsDispatched()
    {
        var router = new RecordingStimulusRouter(StimulusStartOutcome.Started("binding-1", "artifact-1", "wf-exec-1"));
        var limits = HttpEndpointUploadLimits.From(1024, [".XML"], [".exe"], ["APPLICATION/XML"]);
        var store = await StoreWith(Binding("artifact-1", "upload", "POST", upload: limits));
        var middleware = Middleware(router, store, "upload");
        var context = await MultipartContext("/workflows/http/upload", ("doc", "note.xml", "application/xml", "<note/>"));

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        Assert.Equal(StatusCodes.Status202Accepted, context.Response.StatusCode);
        Assert.Single(router.Requests);
    }

    private static async Task<DefaultHttpContext> MultipartContext(
        string path,
        params (string Name, string FileName, string ContentType, string Text)[] files)
    {
        using var content = new MultipartFormDataContent("test-boundary");
        content.Add(new StringContent("Bob"), "owner");
        foreach (var file in files)
        {
            var part = new ByteArrayContent(Encoding.UTF8.GetBytes(file.Text));
            part.Headers.ContentType = new MediaTypeHeaderValue(file.ContentType);
            content.Add(part, file.Name, file.FileName);
        }

        var bytes = await content.ReadAsByteArrayAsync();
        var context = NewContext(path, "POST", bodyStream: new MemoryStream(bytes), contentType: content.Headers.ContentType!.ToString());
        context.Request.ContentLength = bytes.Length;
        return context;
    }
}
