using System.Text;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Elsa.Activities.Http.Tests;

/// <summary>Requests that an HTTP Endpoint refuses before they reach a workflow.</summary>
public sealed class HttpWorkflowRefusalTests
{
    [Theory]
    [InlineData(10L, 1024, 10, 202)]
    [InlineData(10L, 1024, 11, 413)]
    [InlineData(10L, 1024, 100_000, 413)]
    [InlineData(null, 10, 10, 202)]
    [InlineData(null, 10, 11, 413)]
    [InlineData(1024L, 10, 11, 413)]
    public async Task The_smaller_of_the_endpoint_and_host_limits_bounds_the_body(long? endpointLimit, long hostLimit, int size, int status)
    {
        foreach (var declareLength in new[] { true, false })
        {
            var edge = new HttpWorkflowEdge(maxRequestBodyBytes: hostLimit);
            await edge.ServeAsync(HttpWorkflowEdge.Endpoint(starts: true, requestSizeLimit: endpointLimit));

            var body = new MemoryStream(new byte[size]);

            var response = await edge.PostAsync(body, request => request.ContentLength = declareLength ? size : null);

            AssertAnswer(edge, response, status, status == 413 ? "the request body is over 10 bytes" : null);
            if (status == 413) Assert.Equal(declareLength ? 0 : 11, body.Position);
        }
    }

    [Theory]
    [InlineData("text/plain; charset=klingon", "nuqneH", 415, "this endpoint does not read text in the charset klingon")]
    [InlineData("application/xml", "<order/>", 415, "this endpoint reads JSON, text and multipart form bodies, not application/xml")]
    [InlineData("application/x-www-form-urlencoded", "customer=Ada", 415, "this endpoint reads JSON, text and multipart form bodies, not application/x-www-form-urlencoded")]
    [InlineData("text/plain; charset=us-ascii", "caf\u00e9", 400, "the request body is not text in us-ascii")]
    [InlineData("text/plain", "caf\u00e9", 400, "the request body is not text in utf-8")]
    [InlineData("application/json", "{", 400, "the request body is not JSON")]
    [InlineData("application/json", "\"caf\u00e9\"", 400, "the request body is not JSON")]
    [InlineData("application/json", """{"a":"\ud800"}""", 400, "the request body holds JSON that a workflow message cannot")]
    [InlineData("application/json", """{"\ud800":1}""", 400, "the request body holds JSON that a workflow message cannot")]
    public async Task A_body_that_the_endpoint_cannot_read_is_refused(string contentType, string body, int status, string message)
    {
        var edge = await ServedAsync();

        var response = await edge.PostAsync(Body(body), request => request.ContentType = contentType);

        AssertAnswer(edge, response, status, message);
    }

    [Theory]
    [InlineData("multipart/form-data", "--b\r\nContent-Disposition: form-data; name=\"a\"\r\n\r\n1\r\n--b--\r\n")]
    [InlineData("multipart/form-data; boundary=b", "--b\r\nno colon\r\n\r\n1\r\n--b--\r\n")]
    [InlineData("multipart/form-data; boundary=b", "--b\r\nContent-Disposition: form-data; name=\"a\"\r\n\r\ncaf\u00e9\r\n--b--\r\n")]
    [InlineData("multipart/form-data; boundary=b", "--b\r\n\r\nno disposition\r\n--b--\r\n")]
    [InlineData("multipart/form-data; boundary=b", "--b\r\nContent-Disposition: attachment; name=\"a\"\r\n\r\n1\r\n--b--\r\n")]
    [InlineData("multipart/form-data; boundary=b", "--b\r\nContent-Disposition: form-data; name=\"a\"\r\n\r\ncut off")]
    public async Task A_malformed_multipart_form_is_refused(string contentType, string body)
    {
        var edge = await ServedAsync();

        var response = await edge.PostAsync(Body(body), request => request.ContentType = contentType);

        AssertAnswer(edge, response, 400, "the request body is not a valid multipart form");
    }

    [Fact]
    public async Task Json_nested_one_level_too_deep_for_a_workflow_message_is_refused()
    {
        var edge = await ServedAsync();

        var response = await edge.PostAsync(Body(new string('[', 64) + new string(']', 64)), request => request.ContentType = "application/json");

        AssertAnswer(edge, response, 400, "the request body holds JSON that a workflow message cannot");
    }

    [Fact]
    public async Task A_boundary_over_70_characters_is_refused()
    {
        var edge = await ServedAsync();
        var boundary = new string('b', 71);

        var response = await edge.PostAsync(Body($"--{boundary}\r\nContent-Disposition: form-data; name=\"a\"\r\n\r\n1\r\n--{boundary}--\r\n"),
            request => request.ContentType = $"multipart/form-data; boundary={boundary}");

        AssertAnswer(edge, response, 400, "the request body is not a valid multipart form");
    }

    [Fact]
    public async Task Too_many_query_parameters_are_refused()
    {
        var edge = await ServedAsync();

        var response = await edge.PostAsync(Body(""), request => request.QueryString = new("?" + string.Join('&', Enumerable.Range(0, 101).Select(i => $"q{i}=1"))));

        AssertAnswer(edge, response, 414, "The query string has 101 fields; at most 100 are kept.");
    }

    [Fact]
    public async Task Too_large_headers_are_refused()
    {
        var edge = await ServedAsync();

        var response = await edge.PostAsync(Body(""), request =>
        {
            request.Headers.Clear();
            request.Headers["x"] = new string('a', 32 * 1024);
        });

        AssertAnswer(edge, response, 431, "The request headers takes 32769 bytes; at most 32768 are kept.");
    }

    [Fact]
    public async Task A_header_with_other_than_visible_ascii_is_refused()
    {
        var edge = await ServedAsync();

        var response = await edge.PostAsync(Body(""), request => request.Headers["x-name"] = "caf\u00e9");

        AssertAnswer(edge, response, 400, "The request header 'x-name' has a character other than visible ASCII, space or tab in its value.");
    }

    [Fact]
    public async Task A_body_that_fits_the_limit_and_not_a_workflow_message_is_refused()
    {
        const int messageLimit = 15 * 1024 * 1024;
        var edge = new HttpWorkflowEdge(maxRequestBodyBytes: 2 * messageLimit);
        await edge.ServeAsync(HttpWorkflowEdge.Endpoint(starts: true));

        var response = await edge.PostAsync(Body(new string('a', messageLimit)));

        AssertAnswer(edge, response, 413, $"the request is over the {messageLimit:N0} bytes a workflow message can hold");
    }

    private static async Task<HttpWorkflowEdge> ServedAsync()
    {
        var edge = new HttpWorkflowEdge();
        await edge.ServeAsync(HttpWorkflowEdge.Endpoint(starts: true));
        return edge;
    }

    // Latin-1, so that a body with an accent is not UTF-8.
    private static MemoryStream Body(string text) => new(Encoding.Latin1.GetBytes(text));

    private static void AssertAnswer(HttpWorkflowEdge edge, HttpResponse response, int status, string? message)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(status == 202 ? 1 : 0, edge.Events.Keys.Count);
        if (message is not null) Assert.Equal(message, Encoding.UTF8.GetString(((MemoryStream)response.Body).ToArray()));
    }
}
