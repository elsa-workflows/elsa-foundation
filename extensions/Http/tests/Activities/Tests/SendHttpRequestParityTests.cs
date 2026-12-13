using System.Net;
using System.Text.Json;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Runtime.Core.Models;
using RuntimeActivity = Elsa.Activities.Runtime.Core.Contracts.IActivity;
using Elsa.Activities.Testing;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Constants;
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

        Assert.Equal([ActivityOutcomes.Done], completion.Selection.ResolveNames());
        var request = Assert.Single(_requests);
        Assert.Equal(["application/json", "text/plain"], request.Headers["Accept"]);
        Assert.Equal(["north"], request.Headers["X-Acme-Tenant"]);
    }

    [Fact]
    public async Task A_null_header_value_is_sent_as_an_empty_value_and_does_not_fault()
    {
        await using var host = NewHost();

        var completion = await SendAsync(host, requestHeaders: new Dictionary<string, string[]> { ["X-Acme-Trace"] = null! });

        Assert.Equal([ActivityOutcomes.Done], completion.Selection.ResolveNames());
        Assert.Single(_requests);
    }

    [Fact]
    public async Task Empty_content_is_sent_as_an_empty_body_with_its_content_type()
    {
        await using var host = NewHost();

        var completion = await SendAsync(host, content: "", contentType: "application/json");

        Assert.Equal([ActivityOutcomes.Done], completion.Selection.ResolveNames());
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

        Assert.Equal([ActivityOutcomes.Done], completion.Selection.ResolveNames());
        Assert.Equal(new byte[] { 0xe9 }, body);
        Assert.Equal("iso-8859-1", charset);
    }

    [Theory]
    [InlineData("text/plain; charset=not-a-real-charset", "Use a charset this host encodes.")]
    [InlineData("malformed type", "Use a valid media type.")]
    public async Task Invalid_content_type_faults_without_sending(string contentType, string message)
    {
        await using var host = NewHost();
        var activity = ActivatorUtilities.CreateInstance<SendHttpRequest>(host);
        activity.Url = new Uri("https://example.test/resource");
        activity.Content = "body";
        activity.ContentType = contentType;

        var transition = await ((RuntimeActivity)activity).ExecuteAsync(
            new("wfexec-http", "actexec-http", "attempt-http", "node-send-http", CancellationToken.None));

        var fault = Assert.IsAssignableFrom<IActivityFaultTransition>(transition);
        Assert.Equal("http.request.invalid", fault.Fault.Code);
        Assert.Contains(message, fault.Fault.Message, StringComparison.Ordinal);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Null_content_sends_no_body()
    {
        await using var host = NewHost();

        var completion = await SendAsync(host, contentType: "application/json");

        Assert.Equal([ActivityOutcomes.Done], completion.Selection.ResolveNames());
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
