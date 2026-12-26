using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Http.TestRuns;
using Elsa.Activities.Http.Receiving;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Http.Core.Routing;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Activities.Http.Tests;

/// <summary>A Test Run gets the request that a live endpoint would get, and refuses what a live endpoint refuses.</summary>
public sealed class HttpTestRunIngressTests
{
    [Theory]
    [InlineData("application/json", "\"caf\u00e9\"", 400)]
    [InlineData("application/json", """{"a":"\ud800"}""", 400)]
    [InlineData("application/json", "{", 400)]
    [InlineData("text/plain", "caf\u00e9", 400)]
    [InlineData("multipart/form-data; boundary=b", "--b\r\nContent-Disposition: form-data; name=\"a\"\r\n\r\ncaf\u00e9\r\n--b--\r\n", 400)]
    [InlineData("application/x-www-form-urlencoded", "customer=Ada", 415)]
    public async Task A_body_that_a_live_endpoint_refuses_gets_the_same_answer(string contentType, string body, int status)
    {
        var live = new HttpWorkflowEdge();
        await live.ServeAsync(HttpWorkflowEdge.Endpoint(starts: true));
        var testRun = new TestRunEdge();

        var expected = await live.PostAsync(Body(body), request => request.ContentType = contentType);
        var actual = await testRun.PostAsync(Body(body), request => request.ContentType = contentType);

        Assert.Equal(status, actual.StatusCode);
        Assert.Equal((expected.StatusCode, expected.ContentType, Text(expected)), (actual.StatusCode, actual.ContentType, Text(actual)));
        Assert.Null(testRun.Stimulus);
    }

    [Theory]
    [InlineData("application/json", """{"customer":"Ada"}""")]
    [InlineData("text/plain", "hello")]
    [InlineData("multipart/form-data; boundary=b", "--b\r\nContent-Disposition: form-data; name=\"customer\"\r\n\r\nAda\r\n--b\r\nContent-Disposition: form-data; name=\"document\"; filename=\"a.txt\"\r\n\r\nhello\r\n--b--\r\n")]
    public async Task The_workflow_gets_the_message_of_a_live_request(string contentType, string body)
    {
        void Configure(HttpRequest request)
        {
            request.ContentType = contentType;
            request.QueryString = new("?tag=a&tag=b");
        }
        var live = new HttpWorkflowEdge();
        await live.ServeAsync(HttpWorkflowEdge.Endpoint(starts: true));
        var testRun = new TestRunEdge();

        await live.PostAsync(Body(body), Configure);
        var response = await testRun.PostAsync(Body(body), Configure);

        Assert.Equal(202, response.StatusCode);
        var expected = JsonNode.Parse(live.Events.Payload!.Value.GetRawText())!;
        expected["path"] = TestRunEdge.Path;
        Assert.Equal(expected.ToJsonString(), JsonNode.Parse(testRun.Stimulus!.Value.GetRawText())!.ToJsonString());
    }

    [Fact]
    public async Task The_credentials_of_the_Studio_request_never_reach_the_workflow()
    {
        var testRun = new TestRunEdge();

        await testRun.PostAsync(Body("hello"), request =>
        {
            request.Headers.Authorization = "Bearer token";
            request.Headers.Cookie = "session=1";
            request.Headers["Proxy-Authorization"] = "Basic x";
            request.Headers["X-Order"] = "42";
        });

        var headers = testRun.Stimulus!.Value.GetProperty("headers");
        Assert.Equal(["content-type", "x-order"], headers.EnumerateObject().Select(header => header.Name).Order());
    }

    [Theory]
    [InlineData(10L, 1024, 413)]
    [InlineData(null, 10, 413)]
    [InlineData(11L, 1024, 202)]
    [InlineData(null, long.MaxValue, 202)]
    public async Task The_smaller_of_the_endpoint_and_host_limits_bounds_the_body(long? endpointLimit, long hostLimit, int status)
    {
        var testRun = new TestRunEdge(endpointLimit, hostLimit);

        var response = await testRun.PostAsync(Body("hello world"));

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(status == 202 ? "hello world" : null, testRun.Stimulus?.GetProperty("body").GetString());
    }

    [Theory]
    [InlineData("guest", 403)]
    [InlineData("clerk", 202)]
    public async Task A_protected_endpoint_asks_its_own_policy_too(string role, int status)
    {
        var testRun = new TestRunEdge(policy: HttpEndpointAuthorizationFixture.ClerksPolicy, callerRole: role);

        var response = await testRun.PostAsync(Body("hello"));

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(status == 202, testRun.Stimulus is not null);
    }

    // Latin-1, so that a body with an accent is not UTF-8.
    private static MemoryStream Body(string text) => new(Encoding.Latin1.GetBytes(text));

    private static string Text(HttpResponse response) => Encoding.UTF8.GetString(((MemoryStream)response.Body).ToArray());

    /// <summary>The Test Run route of one prepared HTTP Endpoint, for a signed-in caller.</summary>
    private sealed class TestRunEdge(long? requestSizeLimit = null, long maxRequestBodyBytes = 1024, string? policy = null, string callerRole = "guest")
        : ITestRunTargetStore, IWorkflowTestScopeStore, ITestRunTargetDispatcher, IWorkflowExecutionPartitionAccessor, IPermissionAuthorizationService
    {
        internal const string Path = "/workflows/test-runs/run-1/http/orders";
        private static readonly WorkflowTestScope Scope = new("run-1", DateTimeOffset.UtcNow.AddHours(1), null, new("partition"));
        private static readonly WorkflowExecutableIdentity Executable = new("artifact", "definition", "version", "1", "hash");

        internal JsonElement? Stimulus { get; private set; }

        internal async Task<HttpResponse> PostAsync(Stream body, Action<HttpRequest>? configure = null)
        {
            var services = HttpEndpointAuthorizationFixture.Services().AddSingleton<IPermissionAuthorizationService>(this).BuildServiceProvider();
            var context = HttpWorkflowEdge.Post(Path, body, configure);
            context.RequestServices = services;
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, callerRole)], "test"));
            var ingress = new HttpTestRunIngressMiddleware(this, this, this, this,
                Options.Create(new HttpEndpointOptions { MaxRequestBodyBytes = maxRequestBodyBytes }),
                HttpEndpointAuthorizationFixture.Create(), TimeProvider.System);
            await ingress.InvokeAsync(context, _ => throw new InvalidOperationException("The Test Run route must own the request."));
            return context.Response;
        }

        WorkflowExecutionPartition IWorkflowExecutionPartitionAccessor.Current => Scope.Partition;

        ValueTask<PermissionEvaluationResult> IPermissionAuthorizationService.AuthorizeAsync(PermissionEvaluationContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(PermissionEvaluationResult.Success);

        ValueTask<TestRunTarget?> ITestRunTargetStore.FindAsync(string testRunId, CancellationToken cancellationToken)
        {
            var metadata = new Dictionary<string, string>
            {
                [HttpEndpointRouting.TemplateMetadataKey] = "orders",
                [HttpEndpointRouting.MethodMetadataKey] = "POST"
            };
            if (requestSizeLimit is { } limit) metadata[HttpEndpointRouting.RequestSizeLimitMetadataKey] = limit.ToString();
            if (policy is not null) (metadata[HttpEndpointRouting.AuthorizeMetadataKey], metadata[HttpEndpointRouting.PolicyMetadataKey]) = ("true", policy);
            var binding = new WorkflowTriggerBinding("binding", Executable.ArtifactId, Executable.DefinitionId, Executable.ArtifactVersion,
                Executable.ArtifactHash, "node", HttpEndpointStimulus.StimulusType, HttpEndpointStimulus.Hash("orders", "POST"), null, metadata,
                DateTimeOffset.UtcNow, Cardinality: TriggerCardinality.Exclusive);
            return ValueTask.FromResult<TestRunTarget?>(new("run-1", HttpTestRunDriver.StableDriverId, HttpTestRunDriver.StableDriverId,
                HttpTestRunDriver.RequestModeId, Executable, "reference", binding, Scope, "requester", "execution", "key",
                new Dictionary<string, JsonElement>(), new Dictionary<string, object?>(), null, DateTimeOffset.UtcNow));
        }

        ValueTask<WorkflowTestScopeRecord?> IWorkflowTestScopeStore.FindAsync(string scopeId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<WorkflowTestScopeRecord?>(new(Scope, WorkflowTestScopeState.Open, DateTimeOffset.UtcNow));

        ValueTask<TestRunTargetDispatchResult> ITestRunTargetDispatcher.DispatchAsync(string testRunId, JsonElement? stimulusInput, CancellationToken cancellationToken)
        {
            Stimulus = stimulusInput;
            var receipt = new WorkflowExecutionCommandDispatchResult("envelope", "execution", WorkflowExecutionCommandDispatchStatus.Accepted, DateTimeOffset.UtcNow);
            return ValueTask.FromResult(new TestRunTargetDispatchResult(new("execution", Executable, receipt), AlreadyDispatched: false));
        }

        ValueTask<TestRunTarget> ITestRunTargetStore.SaveAsync(TestRunTarget target, CancellationToken cancellationToken) => throw new NotSupportedException();
        ValueTask<TestRunTargetAdmission> ITestRunTargetStore.BeginDispatchAsync(string testRunId, string stimulusDigest, CancellationToken cancellationToken) => throw new NotSupportedException();
        ValueTask<TestRunTarget?> ITestRunTargetStore.CompleteDispatchAsync(string testRunId, TestRunTargetDispatchResult result, CancellationToken cancellationToken) => throw new NotSupportedException();
        ValueTask<TestRunTarget?> ITestRunTargetStore.MarkStoppedAsync(string testRunId, CancellationToken cancellationToken) => throw new NotSupportedException();
        ValueTask<TestRunTarget?> ITestRunTargetStore.RemoveAsync(string testRunId, CancellationToken cancellationToken) => throw new NotSupportedException();
        ValueTask<WorkflowTestScopeRecord> IWorkflowTestScopeStore.CreateAsync(WorkflowTestScope scope, DateTimeOffset createdAt, CancellationToken cancellationToken) => throw new NotSupportedException();
        ValueTask<WorkflowTestScopeCloseResult> IWorkflowTestScopeStore.CloseAsync(WorkflowTestScopeCloseRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        ValueTask<WorkflowTestScopeRecord> IWorkflowTestScopeStore.CompleteAsync(string scopeId, DateTimeOffset completedAt, CancellationToken cancellationToken) => throw new NotSupportedException();
        ValueTask<WorkflowTestScopePage> IWorkflowTestScopeStore.QueryAsync(WorkflowTestScopePageQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
