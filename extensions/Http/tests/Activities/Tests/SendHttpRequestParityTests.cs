using System.Net;
using System.Text.Json;
using Elsa.Activities.Http.Activities;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Activities.Http.Tests.SendHttpRequestTestSupport;

namespace Elsa.Activities.Http.Tests;

/// <summary>
/// Spec 1250: <see cref="SendHttpRequest.RequestHeaders"/> takes one string or an array of strings per header, as Elsa 3
/// did (FR-001), and a non-null empty <see cref="SendHttpRequest.Content"/> is sent as an empty body (FR-008).
/// </summary>
public sealed class SendHttpRequestParityTests
{
    private static readonly System.Reflection.PropertyInfo RequestHeaders =
        typeof(SendHttpRequest).GetProperty(nameof(SendHttpRequest.RequestHeaders))!;

    private readonly List<SentRequest> _requests = [];

    [Fact]
    public void A_single_string_header_reads_as_one_value()
    {
        var value = JsonConversionContract.For(RequestHeaders.PropertyType, RequestHeaders)
            .Read(JsonSerializer.Deserialize<JsonElement>("""{"X-Acme-Tenant":"north","Accept":["application/json","text/plain"]}"""), RequestHeaders.PropertyType);

        var headers = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string[]>>(value);
        Assert.Equal(["north"], headers["X-Acme-Tenant"]);
        Assert.Equal(["application/json", "text/plain"], headers["Accept"]);
    }

    [Fact]
    public async Task Several_values_of_one_header_are_all_sent()
    {
        await using var host = NewHost();

        var completion = await SendAsync(host,
            requestHeaders: new Dictionary<string, string[]> { ["Accept"] = ["application/json", "text/plain"], ["X-Acme-Tenant"] = ["north"] });

        Assert.Equal("Done", completion.Outcome);
        var request = Assert.Single(_requests);
        Assert.Equal(["application/json", "text/plain"], request.Headers["Accept"]);
        Assert.Equal(["north"], request.Headers["X-Acme-Tenant"]);
    }

    [Fact]
    public async Task A_null_header_value_is_sent_as_an_empty_value_and_does_not_fault()
    {
        await using var host = NewHost();

        var completion = await SendAsync(host, requestHeaders: new Dictionary<string, string[]> { ["X-Acme-Trace"] = null! });

        Assert.Equal("Done", completion.Outcome);
        Assert.Single(_requests);
    }

    [Fact]
    public async Task Empty_content_is_sent_as_an_empty_body_with_its_content_type()
    {
        await using var host = NewHost();

        var completion = await SendAsync(host, content: "", contentType: "application/json");

        Assert.Equal("Done", completion.Outcome);
        var request = Assert.Single(_requests);
        Assert.Equal("", request.Body);
        Assert.Equal("application/json", request.MediaType);
    }

    [Fact]
    public async Task A_declared_content_charset_encodes_the_body_and_is_sent_with_it()
    {
        byte[]? body = null;
        string? charset = null;
        await using var host = NewServices(StubTransport(request =>
        {
            var content = Assert.IsType<StringContent>(request.Content);
            body = content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            charset = content.Headers.ContentType?.CharSet;
            return Respond(HttpStatusCode.OK, "ok");
        }));

        var completion = await SendAsync(host, content: "é", contentType: "text/plain; charset=iso-8859-1");

        Assert.Equal("Done", completion.Outcome);
        Assert.Equal(new byte[] { 0xe9 }, body);
        Assert.Equal("iso-8859-1", charset);
    }

    [Theory]
    [InlineData("text/plain; charset=not-a-real-charset", "Use a charset this host encodes.")]
    [InlineData("malformed type", "Use a valid media type.")]
    public async Task Invalid_content_type_faults_without_sending(string contentType, string message)
    {
        await using var host = NewHost();

        var transition = await SendAsync(host, content: "body", contentType: contentType);

        Assert.Equal("http.request.invalid", transition.Fault?.Code);
        Assert.Contains(message, transition.Fault!.Message, StringComparison.Ordinal);
        Assert.Empty(_requests);
    }

    [Theory]
    [InlineData("\"plain\"", "plain")]
    [InlineData("""{"id":7}""", """{"id":7}""")]
    [InlineData("42", "42")]
    public void Content_that_is_not_text_is_its_JSON_text(string json, string expected) =>
        Assert.Equal(expected, Read(nameof(SendHttpRequest.Content), json));

    [Theory]
    [InlineData("[200, \"404\"]", new[] { 200, 404 })]
    [InlineData("204", new[] { 204 })]
    public void Status_codes_read_as_numbers_or_text(string json, int[] expected) =>
        Assert.Equal(expected, Read(nameof(SendHttpRequest.ExpectedStatusCodes), json));

    [Theory]
    [InlineData("250", 250)]
    [InlineData("\"PT2S\"", 2_000)]
    [InlineData("\"00:00:30\"", 30_000)]
    public void A_timeout_reads_as_milliseconds_or_a_time_span(string json, int milliseconds) =>
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), Read(nameof(SendHttpRequest.Timeout), json));

    [Theory]
    [InlineData(nameof(SendHttpRequest.Url), "6")]
    [InlineData(nameof(SendHttpRequest.Url), "\"/relative\"")]
    [InlineData(nameof(SendHttpRequest.Url), "\"ftp://example.test\"")]
    [InlineData(nameof(SendHttpRequest.ExpectedStatusCodes), "[99]")]
    [InlineData(nameof(SendHttpRequest.ExpectedStatusCodes), "[null]")]
    [InlineData(nameof(SendHttpRequest.Timeout), "0")]
    [InlineData(nameof(SendHttpRequest.Timeout), "\"1.00:00:00.001\"")]
    [InlineData(nameof(SendHttpRequest.Timeout), "{}")]
    public void An_input_that_names_no_request_is_refused_with_the_request_fault(string input, string json)
    {
        var refused = Assert.ThrowsAny<JsonException>(() => Read(input, json));

        Assert.Equal("http.request.invalid", Assert.IsAssignableFrom<IRuntimeFaultClassification>(refused).FailureCode);
        Assert.StartsWith($"The HTTP input '{input}' is invalid.", refused.Message, StringComparison.Ordinal);
    }

    private static object? Read(string input, string json)
    {
        var property = typeof(SendHttpRequest).GetProperty(input)!;
        return JsonConversionContract.For(property.PropertyType, property).Read(JsonSerializer.Deserialize<JsonElement>(json), property.PropertyType);
    }

    [Fact]
    public async Task Null_content_sends_no_body()
    {
        await using var host = NewHost();

        var completion = await SendAsync(host, contentType: "application/json");

        Assert.Equal("Done", completion.Outcome);
        var request = Assert.Single(_requests);
        Assert.Null(request.Body);
        Assert.Null(request.MediaType);
    }

    private ServiceProvider NewHost() =>
        NewServices(StubTransport(request =>
        {
            lock (_requests)
                _requests.Add(new SentRequest(
                    request.Headers.ToDictionary(header => header.Key, header => header.Value.ToArray(), StringComparer.OrdinalIgnoreCase),
                    request.Content?.ReadAsStringAsync().GetAwaiter().GetResult(),
                    request.Content?.Headers.ContentType?.MediaType));
            return Respond(HttpStatusCode.OK, "ok");
        }));

    private sealed record SentRequest(IReadOnlyDictionary<string, string[]> Headers, string? Body, string? MediaType);
}
