using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Http.Kernel;
using Elsa.Activities.Http.Models;
using Elsa.Activities.Http.Services;
using Elsa.Primitives.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Xunit;

namespace Elsa.Activities.Http.Tests;

/// <summary>
/// #6954: the endpoint's <c>Request</c> declares <c>form</c>, so an author can pick it. A form request fills it on the
/// kernel, live and in a Test Run, and it stays off the result of any other request.
/// </summary>
public sealed class HttpWorkflowRequestFormTests
{
    private const string Multipart =
        "--b\r\nContent-Disposition: form-data; name=\"customer\"\r\n\r\nAda\r\n" +
        "--b\r\nContent-Disposition: form-data; name=\"tag\"\r\n\r\nnew\r\n" +
        "--b\r\nContent-Disposition: form-data; name=\"tag\"\r\n\r\nvip\r\n" +
        "--b\r\nContent-Disposition: form-data; name=\"document\"; filename=\"a.txt\"\r\nContent-Type: text/plain\r\n\r\nhello\r\n--b--\r\n";

    [Fact]
    public async Task A_multipart_request_fills_the_requests_form_and_keeps_its_files_apart()
    {
        var read = await ReadAsync(Multipart, "multipart/form-data; boundary=b");

        var result = Completed(read);

        Assert.Equal(["Ada"], result.Request.Form!["customer"]);
        Assert.Equal(["new", "vip"], result.Request.Form["tag"]);
        Assert.Equal("Ada", result.ParsedContent!.Value.GetProperty("customer").GetString());
        Assert.Equal("a.txt", Assert.Single(result.Files).FileName);
        Assert.Null(result.Request.Files);      // the files are their own output, so their bytes are stored once
    }

    [Fact]
    public async Task The_form_reads_from_the_serialized_result_as_an_author_picks_it()
    {
        var read = await ReadAsync(Multipart, "multipart/form-data; boundary=b");

        var result = JsonSerializer.SerializeToNode(Completed(read), HttpWorkflowRequest.WireOptions)!;

        Assert.Equal("Ada", result["request"]!["form"]!["customer"]![0]!.GetValue<string>());
        Assert.Equal("vip", result["request"]!["form"]!["tag"]![1]!.GetValue<string>());
    }

    [Fact]
    public async Task A_JSON_object_body_is_no_form()
    {
        var read = await ReadAsync("""{"customer":"Ada"}""", "application/json");

        var result = Completed(read);

        Assert.Null(result.Request.Form);
        Assert.Equal("Ada", result.ParsedContent!.Value.GetProperty("customer").GetString());
        Assert.DoesNotContain("form", JsonSerializer.Serialize(read, HttpWorkflowRequest.WireOptions), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_Test_Run_request_keeps_its_form()
    {
        var submitted = new HttpRequestModel("uploads", "POST",
            new Dictionary<string, string[]> { ["Content-Type"] = ["multipart/form-data; boundary=b"] }, new Dictionary<string, string[]>(), Body: null,
            Form: new Dictionary<string, string[]> { ["customer"] = ["Ada"], ["tag"] = ["new", "vip"] },
            Files: [WorkflowFile.FromBytes("document", "a.txt", "text/plain", "hello"u8)]);

        var stimulus = new HttpTestRunDriver().EncodeStimulus(Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(submitted));

        var result = Completed(stimulus.Deserialize<HttpWorkflowRequest>(HttpWorkflowRequest.WireOptions)!);
        Assert.Equal(["Ada"], result.Request.Form!["customer"]);
        Assert.Equal(["new", "vip"], result.Request.Form["tag"]);
        Assert.Equal("Ada", result.ParsedContent!.Value.GetProperty("customer").GetString());
        Assert.Equal(JsonValueKind.Array, result.ParsedContent.Value.GetProperty("tag").ValueKind);
        Assert.Equal("a.txt", Assert.Single(result.Files).FileName);
    }

    // The request as the workflow receives it: stored, read back, and completed by the endpoint.
    private static HttpEndpointResult Completed(HttpWorkflowRequest request) =>
        JsonSerializer.Deserialize<HttpWorkflowRequest>(JsonSerializer.Serialize(request, HttpWorkflowRequest.WireOptions), HttpWorkflowRequest.WireOptions)!.Result();

    private static async Task<HttpWorkflowRequest> ReadAsync(string body, string contentType)
    {
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
        context.Request.Method = "POST";
        context.Request.Path = "/workflows/uploads";
        context.Request.ContentType = contentType;
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        var route = new HttpWorkflowRoute(null!, "POST", HttpRouteTemplate.Parse("uploads"), true, HttpEndpointStimulusOptions.None);

        var read = await HttpWorkflowRequestReader.ReadAsync(context.Request, new(route, new Dictionary<string, string>()), "uploads", 1024 * 1024, CancellationToken.None);

        Assert.Null(read.Refusal);
        return read.Request!;
    }

    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }
}
