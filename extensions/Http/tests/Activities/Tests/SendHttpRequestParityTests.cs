using System.Net;
using System.Text.Json;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Testing;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Constants;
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
        await using var harness = NewHarness();

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(NewSendNode(
            requestHeaders: new Dictionary<string, string[]> { ["Accept"] = ["application/json", "text/plain"], ["X-Acme-Tenant"] = ["north"] })));

        run.AssertOutcomes(NodeId, ActivityOutcomes.Done);
        var request = Assert.Single(_requests);
        Assert.Equal(["application/json", "text/plain"], request.Headers["Accept"]);
        Assert.Equal(["north"], request.Headers["X-Acme-Tenant"]);
    }

    [Fact]
    public async Task A_null_header_value_is_sent_as_an_empty_value_and_does_not_fault()
    {
        await using var harness = NewHarness();

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(NewSendNode(
            requestHeaders: new Dictionary<string, string[]> { ["X-Acme-Trace"] = null! })));

        run.AssertOutcomes(NodeId, ActivityOutcomes.Done);
        Assert.Single(_requests);
    }

    [Fact]
    public async Task Empty_content_is_sent_as_an_empty_body_with_its_content_type()
    {
        await using var harness = NewHarness();

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(NewSendNode(content: "", contentType: "application/json")));

        run.AssertOutcomes(NodeId, ActivityOutcomes.Done);
        var request = Assert.Single(_requests);
        Assert.Equal("", request.Body);
        Assert.Equal("application/json", request.MediaType);
    }

    [Fact]
    public async Task Null_content_sends_no_body()
    {
        await using var harness = NewHarness();

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(NewSendNode(contentType: "application/json")));

        run.AssertOutcomes(NodeId, ActivityOutcomes.Done);
        var request = Assert.Single(_requests);
        Assert.Null(request.Body);
        Assert.Null(request.MediaType);
    }

    private WorkflowExecutionHarness NewHarness() =>
        NewStubbedHarness(request =>
        {
            lock (_requests)
                _requests.Add(new SentRequest(
                    request.Headers.ToDictionary(header => header.Key, header => header.Value.ToArray(), StringComparer.OrdinalIgnoreCase),
                    request.Content?.ReadAsStringAsync().GetAwaiter().GetResult(),
                    request.Content?.Headers.ContentType?.MediaType));
            return Respond(HttpStatusCode.OK, "ok");
        });

    private sealed record SentRequest(IReadOnlyDictionary<string, string[]> Headers, string? Body, string? MediaType);
}
