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
        Assert.False(JsonSerializer.SerializeToElement(read, HttpWorkflowRequest.WireOptions).TryGetProperty("formBody", out _));
    }

    [Fact]
    public async Task Field_names_that_differ_only_by_case_stay_apart()
    {
        var read = await ReadAsync(
            "--b\r\nContent-Disposition: form-data; name=\"Customer\"\r\n\r\nA\r\n" +
            "--b\r\nContent-Disposition: form-data; name=\"customer\"\r\n\r\nb\r\n--b--\r\n", "multipart/form-data; boundary=b");

        var completed = HttpEndpoint.CompleteRequest(JsonSerializer.SerializeToElement(read, HttpWorkflowRequest.WireOptions));

        Assert.Equal("Complete", completed.Kind.ToString());
        var form = completed.Result!.Value.GetProperty("request").GetProperty("form");
        Assert.Equal("A", form.GetProperty("Customer")[0].GetString());
        Assert.Equal("b", form.GetProperty("customer")[0].GetString());
    }

    [Theory]
    [InlineData("""{"a":1}""")]
    [InlineData("""{"a":["x",null]}""")]
    [InlineData("""{"a":{"b":"c"}}""")]
    [InlineData("""{"a":"x","a":"y"}""")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    [InlineData("""["x"]""")]
    [InlineData("null")]
    public void A_stored_form_that_is_no_form_of_text_fields_is_an_invalid_request(string body)
    {
        using var stored = JsonDocument.Parse($$"""{"method":"POST","path":"/uploads","body":{{body}},"formBody":true}""");

        var completed = HttpEndpoint.CompleteRequest(stored.RootElement);

        Assert.Equal("Fault", completed.Kind.ToString());
        Assert.Equal("http.request.invalid", completed.Fault!.Code);
    }

    [Theory]
    [InlineData("""{"method":"POST","path":"/uploads","body":{},"formBody":true}""", "Complete")]
    [InlineData("""{"method":"POST","path":"/uploads","formBody":true}""", "Fault")]
    public void A_stored_form_needs_a_body_and_an_empty_one_is_a_form_without_fields(string request, string kind)
    {
        using var stored = JsonDocument.Parse(request);

        var completed = HttpEndpoint.CompleteRequest(stored.RootElement);

        Assert.Equal(kind, completed.Kind.ToString());
        if (kind == "Fault") Assert.Equal("http.request.invalid", completed.Fault!.Code);
        else Assert.False(completed.Result!.Value.GetProperty("request").TryGetProperty("form", out var form) && form.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task An_upload_without_fields_has_no_form_live_and_in_a_Test_Run()
    {
        const string upload = "--b\r\nContent-Disposition: form-data; name=\"document\"; filename=\"a.txt\"\r\nContent-Type: text/plain\r\n\r\nhello\r\n--b--\r\n";
        var submitted = new HttpRequestModel("uploads", "POST",
            new Dictionary<string, string[]> { ["Content-Type"] = ["multipart/form-data; boundary=b"] }, new Dictionary<string, string[]>(), Body: null,
            Files: [WorkflowFile.FromBytes("document", "a.txt", "text/plain", "hello"u8)]);

        var live = Completed(await ReadAsync(upload, "multipart/form-data; boundary=b"));
        var testRun = Completed(Encoded(submitted));

        foreach (var result in new[] { live, testRun })
        {
            Assert.Null(result.Request.Form);
            Assert.Equal("{}", result.ParsedContent!.Value.GetRawText());
            Assert.Equal("a.txt", Assert.Single(result.Files).FileName);
        }
    }

    [Fact]
    public void A_url_encoded_Test_Run_request_stays_as_it_was()
    {
        // The live edge answers 415 to this content type (#6973), so a Test Run shows no form for it either.
        var submitted = new HttpRequestModel("uploads", "POST",
            new Dictionary<string, string[]> { ["Content-Type"] = ["application/x-www-form-urlencoded"] }, new Dictionary<string, string[]>(), Body: "customer=Ada",
            Form: new Dictionary<string, string[]> { ["customer"] = ["Ada"] });

        var result = Completed(Encoded(submitted));

        Assert.Null(result.Request.Form);
        Assert.Null(result.ParsedContent);
    }

    [Fact]
    public void A_Test_Run_request_keeps_its_form()
    {
        var submitted = new HttpRequestModel("uploads", "POST",
            new Dictionary<string, string[]> { ["Content-Type"] = ["multipart/form-data; boundary=b"] }, new Dictionary<string, string[]>(), Body: null,
            Form: new Dictionary<string, string[]> { ["customer"] = ["Ada"], ["tag"] = ["new", "vip"] },
            Files: [WorkflowFile.FromBytes("document", "a.txt", "text/plain", "hello"u8)]);

        var result = Completed(Encoded(submitted));
        Assert.Equal(["Ada"], result.Request.Form!["customer"]);
        Assert.Equal(["new", "vip"], result.Request.Form["tag"]);
        Assert.Equal("Ada", result.ParsedContent!.Value.GetProperty("customer").GetString());
        Assert.Equal(JsonValueKind.Array, result.ParsedContent.Value.GetProperty("tag").ValueKind);
        Assert.Equal("a.txt", Assert.Single(result.Files).FileName);
    }

    // A submitted Test Run request as the driver hands it to the kernel.
    private static HttpWorkflowRequest Encoded(HttpRequestModel submitted) =>
        new HttpTestRunDriver().EncodeStimulus(Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(submitted))
            .Deserialize<HttpWorkflowRequest>(HttpWorkflowRequest.WireOptions)!;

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
