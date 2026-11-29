using System.Net;
using Elsa.Activities.Http.Constants;
using Elsa.Activities.Primitives;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Testing;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Activities.Http.Tests.SendHttpRequestTestSupport;

namespace Elsa.Activities.Http.Tests;

/// <summary>
/// In-process execution coverage for the <c>SendHttpRequest</c> activity running through the real workflow
/// agent on the shared <see cref="WorkflowExecutionHarness"/>. The activity is constructed by the production
/// <see cref="Elsa.Activities.Primitives.Constructors.ClrActivityConstructor"/> (registered by
/// <see cref="ActivitiesPrimitivesFeature"/>), and the outbound transport is stubbed by overriding the named
/// client's primary handler — so the tests exercise the descriptor → construct → bind → execute path and the
/// activity's outcome mapping without a live network.
/// </summary>
public sealed class SendHttpRequestExecutionTests
{
    // Values are built at run time from a Guid so no credential-shaped
    // literal sits in source; the stub answers without repeating any request header.
    private readonly string _authorizationValue = NewHeaderValue();
    private readonly string _headersEntryValue = NewHeaderValue("Basic");
    private readonly List<IReadOnlyDictionary<string, string[]>> _requests = [];

    [Fact]
    public async Task SuccessfulResponse_WithoutExpectedCodes_EmitsDoneOutcome()
    {
        await using var harness = NewHarness(_ => Respond(HttpStatusCode.OK, "hello"));

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(NewSendNode()));

        run.AssertOutcomes(NodeId, ActivityOutcomes.Done);
        run.AssertWorkflowCompleted();
    }

    [Fact]
    public async Task Response_MatchingExpectedCode_BranchesOnStatusCodeOutcome()
    {
        await using var harness = NewHarness(_ => Respond(HttpStatusCode.Created, "made"));

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(
            NewSendNode(expectedStatusCodes: new[] { 201, 202 })));

        // Issue #926: a matching status branches on the outcome port named after its numeric code.
        run.AssertOutcomes(NodeId, "201");
        run.AssertWorkflowCompleted();
    }

    [Fact]
    public async Task Response_NotMatchingExpectedCode_BranchesOnUnmatchedStatusCodeOutcome()
    {
        await using var harness = NewHarness(_ => Respond(HttpStatusCode.OK, "ok"));

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(
            NewSendNode(expectedStatusCodes: new[] { 201 })));

        run.AssertOutcomes(NodeId, HttpActivityOutcomes.UnmatchedStatusCode);
        run.AssertWorkflowCompleted();
    }

    // Spec 1208 FR-002b: with expected codes configured the pinned set has no Done, so every response, matched or not,
    // completes with a named selection, never an unspecified one.
    [Theory]
    [InlineData(HttpStatusCode.Created, "201")]
    [InlineData(HttpStatusCode.OK, HttpActivityOutcomes.UnmatchedStatusCode)]
    public async Task With_expected_codes_every_response_completes_with_a_named_selection(HttpStatusCode status, string expected)
    {
        await using var harness = NewHarness(_ => Respond(status, "body"));

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(
            NewSendNode(expectedStatusCodes: new[] { 201, 202 })));

        var completion = run.AssertCompleted(NodeId).Completion;
        Assert.True(completion is not null, "SendHttpRequest recorded no completion, so its selection is unknown.");
        Assert.Equal(OutcomeSelectionState.Named, completion.Selection.State);
        Assert.Equal([expected], completion.Selection.ResolveNames());
    }

    [Fact]
    public async Task ErrorStatus_WithoutExpectedCodes_EmitsFailedOutcome()
    {
        await using var harness = NewHarness(_ => Respond(HttpStatusCode.InternalServerError, "boom"));

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(NewSendNode()));

        run.AssertOutcomes(NodeId, HttpActivityOutcomes.Failed);
        run.AssertWorkflowCompleted();
    }

    [Fact]
    public async Task TransportFailure_EmitsFailedOutcome()
    {
        await using var harness = NewHarness(_ => throw new HttpRequestException("no route to host"));

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(NewSendNode()));

        run.AssertOutcomes(NodeId, HttpActivityOutcomes.Failed);
        run.AssertWorkflowCompleted();
    }

    [Fact]
    public async Task UnboundConnection_LeavesTheRequestHeadersEntryUnchanged()
    {
        await using var harness = NewHarness(_ => Respond(HttpStatusCode.OK, "hello"));

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(NewSendNode(
            requestHeaders: new Dictionary<string, string[]> { ["authorization"] = [_headersEntryValue] })));

        run.AssertOutcomes(NodeId, ActivityOutcomes.Done);
        Assert.Equal([_headersEntryValue], Assert.Single(AuthorizationHeaders(Assert.Single(_requests))));
    }

    [Fact]
    public async Task BoundConnection_WithoutConnectionsWorkflows_FaultsBeforeSend()
    {
        await using var harness = NewHarness(_ => Respond(HttpStatusCode.OK, "hello"));

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(NewSendNode(
            connection: new ConnectionReference("acme-api", "http"))));

        var state = run.State(NodeId);
        Assert.Equal(ActivityExecutionStatus.Faulted, state.Status);
        Assert.Contains("acme-api", state.Fault!.Message, StringComparison.Ordinal);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Result_HoldsOnlyTheResponse_AndNotRequestHeaderValues()
    {
        await using var harness = NewHarness(_ =>
        {
            var response = Respond(HttpStatusCode.OK, "stub body");
            response.Headers.Add("X-Stub", "answered");
            return response;
        });

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(NewSendNode(
            requestHeaders: new Dictionary<string, string[]> { ["authorization"] = [_headersEntryValue], ["X-Trace"] = ["sent"] })));

        var result = run.AssertCompleted(NodeId).Completion!.Result.InlineValue!.Value;
        var serialized = result.GetRawText();
        Assert.DoesNotContain(_authorizationValue, serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(_headersEntryValue, serialized, StringComparison.Ordinal);
        Assert.Equal("stub body", result.GetProperty("responseBody").GetString());
        // The stub's own headers only: its X-Stub header and the Content-Length and Content-Type its body carries, no request header.
        var responseHeaders = result.GetProperty("responseHeaders").EnumerateObject().Select(header => header.Name).Order(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["Content-Length", "Content-Type", "X-Stub"], responseHeaders);
    }

    private static string[][] AuthorizationHeaders(IReadOnlyDictionary<string, string[]> request) =>
        request.Where(header => string.Equals(header.Key, "Authorization", StringComparison.OrdinalIgnoreCase))
            .Select(header => header.Value)
            .ToArray();

    private WorkflowExecutionHarness NewHarness(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        SendHttpRequestTestSupport.NewStubbedHarness(request =>
        {
            lock (_requests)
                _requests.Add(request.Headers.ToDictionary(header => header.Key, header => header.Value.ToArray(), StringComparer.OrdinalIgnoreCase));
            return responder(request);
        });
}
