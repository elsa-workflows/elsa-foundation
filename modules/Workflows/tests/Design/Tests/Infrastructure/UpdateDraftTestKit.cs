using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Design.Tests.Infrastructure;

/// <summary>Builders and drivers for tests that save a Draft through <c>IUpdateDraftCommand</c>.</summary>
internal static class UpdateDraftTestKit
{
    // Each lifecycle operation gets a fresh operation key. The operation key is
    // a caller-supplied idempotency/replay token: reusing one constant across distinct operations makes
    // the second call replay (or conflict on different material). Distinct authoring actions in a test
    // are distinct operations, so they carry distinct keys.
    private static DesignOperationKey NextOperationKey() => new($"workflow-design-test-{Guid.NewGuid():N}");

    public static async Task<string> SeedEmptyDraft(WorkflowsDesignTestHost host, string workflowDefinitionId = "wf-1")
    {
        await host.EnsureDefinition(workflowDefinitionId);
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ICreateDraftCommand>().Execute(NextOperationKey(), workflowDefinitionId);
    }

    public static async Task Update(
        WorkflowsDesignTestHost host,
        string draftId,
        WorkflowDefinitionState state)
    {
        using var scope = host.Services.CreateScope();
        var command = scope.ServiceProvider.GetRequiredService<IUpdateDraftCommand>();
        await command.Execute(NextOperationKey(), new UpdateDraftRequest(draftId, state, []));
    }

    /// <summary>A state whose root is the one <paramref name="activity"/>.</summary>
    public static WorkflowDefinitionState State(ActivityNode activity, IEnumerable<VariableDefinition>? variables = null) =>
        new(Variables: variables ?? [], RootActivity: activity, Inputs: [], Outputs: [], StrategyOptions: null);

    public static ActivityNode Node(string nodeId) => new(NodeId: nodeId, ActivityVersionId: "av-1", Inputs: [], Outputs: []);

    public static VariableDefinition Variable(string referenceKey, string name) =>
        new(referenceKey, name, new TypeReference(nameof(String)), null, null);
}
