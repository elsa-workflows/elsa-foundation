using System.Text.Json;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows;
using Elsa.AI.Workflows.Runtime;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.AI.Tests;

// Spec 1193 SC-009 (FR-027): the Design-only and combined deployment shapes each start, serve their supported journeys and
// report the unsupported ones as explicitly unavailable. The Runtime-only shape is proven AppDomain-wide in
// Elsa.AI.Workflows.Runtime.Tests, which composes no Design assembly.
public sealed class WorkflowDeploymentShapeTests
{
    private const string Module = "Elsa.Studio.Workflows";

    [Fact]
    public async Task A_design_only_host_serves_versions_and_reports_the_Executable_and_Run_journeys_as_explicitly_unavailable()
    {
        using var root = Compose(runtime: false);
        using var scope = root.CreateScope();
        var session = await SessionAsync(scope);
        var collector = scope.ServiceProvider.GetRequiredService<IAssistantContextCollector>();

        var version = await collector.CollectAsync(AssistantPolicy.Default, Request(session, WorkflowVersionAssistantTests.Reference("definition-1", "v2")));
        Assert.True(version.Succeeded, version.Error?.Message);
        Assert.Contains(version.Value!.Attachments, item => item.ContentType == "workflows.version");

        var executable = await collector.CollectAsync(AssistantPolicy.Default, Request(session, Executable()));
        Assert.False(executable.Succeeded);
        var refusal = Assert.Single(executable.Value!.Diagnostics, item => item.Required);
        Assert.Equal(("assistant.context.kind_unsupported", "No installed module admits the supplied context kind and owner."), (refusal.Code, refusal.Message));
        Assert.DoesNotContain(executable.Value.Attachments, item => item.ContentType == "workflows.executable");

        // Spec 1193 slice G (story 9 scenario 6): a Run reference is explicitly unavailable in the same way.
        var run = await collector.CollectAsync(AssistantPolicy.Default, Request(session, Run()));
        Assert.False(run.Succeeded);
        var runRefusal = Assert.Single(run.Value!.Diagnostics, item => item.Required);
        Assert.Equal(("assistant.context.kind_unsupported", "No installed module admits the supplied context kind and owner."), (runRefusal.Code, runRefusal.Message));
        Assert.DoesNotContain(run.Value.Attachments, item => item.ContentType == "workflows.run");

        var tools = await Tools(scope);
        Assert.Contains("workflow_read_version", tools);
        Assert.DoesNotContain("workflow_read_executable", tools);
        Assert.DoesNotContain("workflow_read_run", tools);
        Assert.DoesNotContain(await Capabilities(scope), id => id is "workflow.executable-explain" or "workflow.run-explain");
    }

    [Fact]
    public async Task A_combined_host_serves_version_Executable_and_Run_journeys_side_by_side()
    {
        using var root = Compose(runtime: true);
        using var scope = root.CreateScope();
        var session = await SessionAsync(scope);

        var collected = await scope.ServiceProvider.GetRequiredService<IAssistantContextCollector>().CollectAsync(AssistantPolicy.Default,
            Request(session, WorkflowVersionAssistantTests.Reference("definition-1", "v2"), Executable(), Run()));

        Assert.True(collected.Succeeded, collected.Error?.Message);
        Assert.Empty(collected.Value!.Diagnostics);
        var version = Assert.Single(collected.Value.Attachments, item => item.ContentType == "workflows.version");
        var executable = Assert.Single(collected.Value.Attachments, item => item.ContentType == "workflows.executable");
        Assert.Equal(("workflows.version-context", "workflows.executable-context"), (version.ContributorId, executable.ContributorId));
        Assert.Equal(new AssistantResourceTarget(Module, "workflow-executable", "artifact-1", "sha256:artifact"), executable.Target);
        var run = Assert.Single(collected.Value.Attachments, item => item.ContentType == "workflows.run");
        Assert.Equal(("workflows.run-context", new AssistantResourceTarget(Module, "workflow-run", "run-1", "run-1")), (run.ContributorId, run.Target));
        var tools = await Tools(scope);
        Assert.Contains("workflow_read_version", tools);
        Assert.Contains("workflow_read_executable", tools);
        Assert.Contains("workflow_read_run", tools);
        Assert.Contains("workflow.run-explain", await Capabilities(scope));
        Assert.Contains("workflow.version-explain", await Capabilities(scope));
        Assert.Contains("workflow.executable-explain", await Capabilities(scope));
    }

    private static ServiceProvider Compose(bool runtime) => AssistantTestServices.Create(services =>
    {
        new AssistantWorkflowsFeature().ConfigureServices(services);
        services.AddSingleton<IWorkflowDefinitionAuthorizer>(new WorkflowVersionAssistantTests.Owner("definition-1"));
        services.AddSingleton<IWorkflowVersionReader>(new WorkflowVersionAssistantTests.FixtureReader());
        services.AddScoped<IActivityStructureService>(_ => new DefaultActivityStructureService([new WorkflowVersionAssistantTests.FlowHandler()]));
        if (!runtime) return;
        new AssistantWorkflowsRuntimeFeature().ConfigureServices(services);
        services.AddSingleton<IWorkflowExecutableInspection>(new Inspection());
        services.AddSingleton<IWorkflowRunInspection>(new RunInspection());
    });

    private static async Task<AssistantSession> SessionAsync(IServiceScope scope) =>
        await scope.ServiceProvider.GetRequiredService<IAssistantSessionService>().CreateAsync(new("tenant-1", "actor-1", "conversation-1", "test-provider", "explain", null,
            AssistantPolicy.Default, new Dictionary<string, string>()));

    private static AssistantContextRequest Request(AssistantSession session, params AssistantContextAttachment[] callers) =>
        new(session.Id, "unbound", new Dictionary<string, string>()) { CallerAttachments = callers };

    private static async Task<string[]> Tools(IServiceScope scope) =>
        (await scope.ServiceProvider.GetRequiredService<IAssistantToolRegistry>().ListAsync()).Select(tool => tool.Descriptor.Name).ToArray();

    private static async Task<string[]> Capabilities(IServiceScope scope)
    {
        var all = new List<string>();
        foreach (var provider in scope.ServiceProvider.GetServices<IAssistantCapabilityProvider>())
            all.AddRange((await provider.GetCapabilitiesAsync()).Select(item => item.Id));
        return [.. all];
    }

    private static AssistantContextAttachment Executable() =>
        new("workflows.executable:artifact-1", "workflow-executable", "artifact-1", "Executable", "workflows.executable", AssistantContextSensitivity.Internal, "screen",
            "Workflow Executable", JsonSerializer.SerializeToElement(new { artifactId = "artifact-1", artifactHash = "sha256:artifact", sourceReferenceId = (string?)null }),
            new Dictionary<string, string>())
        { ModuleId = Module, SchemaVersion = "1", Target = new(Module, "workflow-executable", "artifact-1", "sha256:artifact"), Origin = AssistantContextOrigin.ClientSnapshot };

    private static AssistantContextAttachment Run() =>
        new("workflows.run:run-1", "workflow-run", "run-1", "Run", "workflows.run", AssistantContextSensitivity.Internal, "screen", "Workflow Run",
            JsonSerializer.SerializeToElement(new { workflowExecutionId = "run-1", activityExecutionId = (string?)null }), new Dictionary<string, string>())
        { ModuleId = Module, SchemaVersion = "1", Target = new(Module, "workflow-run", "run-1", "run-1"), Origin = AssistantContextOrigin.ClientSnapshot };

    private sealed class RunInspection : IWorkflowRunInspection
    {
        public ValueTask<WorkflowRunInspectionDetails?> GetAsync(WorkflowRunInspectionRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<WorkflowRunInspectionDetails?>(request.WorkflowExecutionId != "run-1" ? null : new(
                new("run-1", "artifact-1", "sha256:artifact", "definition-1", "v2", "2.0.0", "Faulted", null, "Production", true, DateTimeOffset.UnixEpoch,
                    DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, 0, 0, true, null, null),
                [], new([], 0, null), null, true, true, "Durable", "activity-level", DateTimeOffset.UnixEpoch));
    }

    private sealed class Inspection : IWorkflowExecutableInspection
    {
        public ValueTask<WorkflowExecutableInspectionDetails?> GetAsync(string artifactId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<WorkflowExecutableInspectionDetails?>(artifactId != "artifact-1" ? null : new("artifact-1", "sha256:artifact", DateTimeOffset.UnixEpoch,
                "Elsa.Flowchart", "1.0.0", 1, 1, new("root", "root", "Elsa.Flowchart", "1.0.0", null, [], [], []),
                [new("published-1", "Published", null, null, null, "definition-1", "v2", "2.0.0", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, true)], []));
    }
}
