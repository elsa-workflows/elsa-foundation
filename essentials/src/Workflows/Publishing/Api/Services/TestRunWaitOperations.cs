using System.Text.Json;
using Elsa.Workflows.Publishing.Api.Handlers;
using Elsa.Workflows.Publishing.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Publishing.Api.Services;

/// <summary>Test-control replacement seam for inspecting and deliberately driving active waits.</summary>
public interface ITestRunWaitOperations
{
    Task<TestRunWaitsView> GetAsync(string testRunId, CancellationToken cancellationToken);
    Task<TestRunEventView> DeliverAsync(TestRunEventRequest request, CancellationToken cancellationToken);
}

internal sealed class TestRunWaitOperations(
    IWorkflowTestRunStarter testRuns,
    IWorkflowTestScopeStore scopes,
    IWorkflowExecutableStore executables,
    IEnumerable<ITestRunWaitDriver> drivers,
    TimeProvider time,
    IWorkflowTestRunWaitControl control) : ITestRunWaitOperations
{
    public async Task<TestRunWaitsView> GetAsync(string testRunId, CancellationToken cancellationToken) =>
        await FindOpenRunAsync(testRunId, cancellationToken) is { } run
            ? new((await ReadContextsAsync(run, cancellationToken)).Select(DescribeWait).ToArray())
            : new([]);

    public async Task<TestRunEventView> DeliverAsync(TestRunEventRequest request, CancellationToken cancellationToken)
    {
        if (await FindOpenRunAsync(request.TestRunId, cancellationToken) is not { } run) return Missing();
        if (ValidateRequest(request) is { } invalid) return invalid;
        var configuration = TestRunDeliveryReceipt.Digest(JsonSerializer.SerializeToElement(new { modeId = request.ModeId, data = request.Data }));
        var receipt = new TestRunDeliveryReceipt(request.TestRunId, request.DeliveryId, request.WaitId, configuration);
        var prior = await control.DeliverAsync(run.Scope.Scope, run.Execution, receipt, null, cancellationToken);
        if (prior != "Unseen") return DeliveryResult(prior);
        var context = (await ReadContextsAsync(run, cancellationToken)).SingleOrDefault(wait => wait.Wait.BookmarkId == request.WaitId);
        if (context is null) return DeliveryResult("NoLongerWaiting");
        var matches = drivers.Where(driver => driver.Supports(context)).ToArray();
        if (matches is not [var driver]) return new("Rejected", "No single installed module can deliver to this wait.");
        var validation = driver.Validate(context, request.ModeId, request.Data);
        if (!validation.IsValid)
            return new("Rejected", string.Join(" ", validation.Findings.Select(finding => finding.Message)));
        var stimulus = await driver.PrepareAsync(new(context, request.ModeId, request.Data), cancellationToken);
        receipt = new(request.TestRunId, request.DeliveryId, request.WaitId, configuration, TestRunDeliveryReceipt.Digest(stimulus));
        return DeliveryResult(await control.DeliverAsync(run.Scope.Scope, run.Execution, receipt, stimulus, cancellationToken));
    }

    private sealed record OpenRun(string Execution, WorkflowExecutable Executable, WorkflowTestScopeRecord Scope);

    private async ValueTask<OpenRun?> FindOpenRunAsync(string testRunId, CancellationToken token)
    {
        if (await testRuns.GetAsync(testRunId, token) is not { WorkflowExecutionId: { } execution, ArtifactId: { } artifact } run ||
            await scopes.FindAsync(run.TestRunId, token) is not { State: WorkflowTestScopeState.Open } scope ||
            scope.IsolatedActor?.ActorReference != execution || scope.Scope.IsExpired(time.GetUtcNow()) ||
            await executables.FindAsync(artifact, token) is not { } executable)
            return null;
        return new(execution, executable, scope);
    }

    private async ValueTask<IReadOnlyList<TestRunWaitContext>> ReadContextsAsync(OpenRun run, CancellationToken token)
    {
        var waits = await control.ReadAsync(run.Scope.Scope, run.Execution, token);
        var result = new List<TestRunWaitContext>();
        var declared = run.Executable.ResumeTargets.Values.ToLookup(target => target.ExecutableNodeId, StringComparer.Ordinal);
        foreach (var wait in waits)
        {
            if (!run.Executable.NodesById.TryGetValue(wait.NodeId, out var node)) continue;
            var separator = wait.Event.IndexOf(':');
            if (separator <= 0) continue;
            var keyNamespace = wait.Event[..separator];
            var targets = declared[wait.NodeId].Select(target => Context(target.ResumeTargetId)).ToArray();
            if (targets.Length == 0)
                result.Add(Context(WorkflowExecutableResumeTarget.ComposeScopedId(wait.NodeId, "wait:" + keyNamespace)));
            else if (targets is [var only])
                result.Add(only);
            else if (targets.Where(candidate => drivers.Any(driver => driver.Supports(candidate))).ToArray() is [var supported])
                result.Add(supported);

            TestRunWaitContext Context(string target) => new(run.Executable, node,
                new BookmarkState(wait.WaitId, run.Execution, wait.FrameId, wait.NodeId, target, keyNamespace,
                    wait.Event, null, new Dictionary<string, string>(), run.Scope.CreatedAt, run.Scope.Scope.ExpiresAt));
        }
        return result;
    }

    private TestRunWaitView DescribeWait(TestRunWaitContext context)
    {
        var matches = drivers.Where(driver => driver.Supports(context)).ToArray();
        var label = context.Node.Metadata.GetValueOrDefault("displayName") ?? context.Node.AuthoredActivityId;
        return matches.Length == 1
            ? new(context.Wait.BookmarkId, context.Node.AuthoredActivityId, label, matches[0].DriverId, true, null, matches[0].Describe(context))
            : new(context.Wait.BookmarkId, context.Node.AuthoredActivityId, label, null, false,
                matches.Length == 0 ? "No installed module supports test delivery to this wait." : "Multiple module drivers claim this wait.", []);
    }

    private static TestRunEventView? ValidateRequest(TestRunEventRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.WaitId) || string.IsNullOrWhiteSpace(request.ModeId))
            return new("Rejected", "Select an active wait and a delivery mode.");
        return Guid.TryParseExact(request.DeliveryId, "D", out _) ? null : new("Rejected", "The event delivery ID must be a UUID.");
    }

    private static TestRunEventView Missing() => new("Rejected", "This test run is missing, stopped or expired.");

    private static TestRunEventView DeliveryResult(string status) => status switch
    {
        "Delivered" or "AlreadyDelivered" => new(status),
        "Conflict" => new("Rejected", "This delivery ID already names different data or another wait."),
        "Limit" => new("Rejected", "This test run reached its manual event delivery limit. Start a new test run."),
        "Pending" => new("Pending", "This delivery is queued. Refresh its result before retrying."),
        "NoLongerWaiting" => new("NoLongerWaiting", "The selected wait is no longer active."),
        _ => Missing()
    };
}
