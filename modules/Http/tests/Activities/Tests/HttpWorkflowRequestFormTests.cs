using System.Text;
using System.Text.Json;
using Elsa.Activities.Http.Receiving;
using Elsa.Serialization.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Xunit;

namespace Elsa.Activities.Http.Tests;

/// <summary>
/// #6954: the endpoint's <c>Request</c> declares <c>form</c>, so an author can pick it. A form request fills it, and it
/// stays off the result of any other request.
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
    }

    [Fact]
    public async Task The_form_reads_from_the_serialized_result_as_an_author_picks_it()
    {
        var read = await ReadAsync(Multipart, "multipart/form-data; boundary=b");

        var result = JsonSerializer.SerializeToNode(Completed(read), JsonBaseline.Options)!;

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
        Assert.False(JsonSerializer.SerializeToElement(read, JsonBaseline.Options).TryGetProperty("formBody", out _));
    }

    [Fact]
    public async Task Field_names_that_differ_only_by_case_stay_apart()
    {
        var read = await ReadAsync(
            "--b\r\nContent-Disposition: form-data; name=\"Customer\"\r\n\r\nA\r\n" +
            "--b\r\nContent-Disposition: form-data; name=\"customer\"\r\n\r\nb\r\n--b--\r\n", "multipart/form-data; boundary=b");

        var completed = HttpEndpoint.CompleteRequest(JsonSerializer.SerializeToElement(read, JsonBaseline.Options));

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
    public async Task An_upload_without_fields_has_no_form()
    {
        const string upload = "--b\r\nContent-Disposition: form-data; name=\"document\"; filename=\"a.txt\"\r\nContent-Type: text/plain\r\n\r\nhello\r\n--b--\r\n";

        var result = Completed(await ReadAsync(upload, "multipart/form-data; boundary=b"));

        Assert.Null(result.Request.Form);
        Assert.Equal("{}", result.ParsedContent!.Value.GetRawText());
        Assert.Equal("a.txt", Assert.Single(result.Files).FileName);
    }

    // The request as the workflow receives it: stored, read back, and completed by the endpoint.
    private static HttpEndpointResult Completed(HttpWorkflowRequest request) =>
        JsonSerializer.Deserialize<HttpWorkflowRequest>(JsonSerializer.Serialize(request, JsonBaseline.Options), JsonBaseline.Options)!.Result();

    private static async Task<HttpWorkflowRequest> ReadAsync(string body, string contentType)
    {
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
        context.Request.Method = "POST";
        context.Request.Path = "/workflows/uploads";
        context.Request.ContentType = contentType;
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));

        var read = await HttpWorkflowRequestReader.ReadAsync(context.Request, HttpEndpointStimulusOptions.None, new Dictionary<string, string>(), "uploads", 1024 * 1024, CancellationToken.None);

        Assert.Null(read.Refusal);
        return read.Payload.Deserialize<HttpWorkflowRequest>(JsonBaseline.Options)!;
    }

    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }
}
