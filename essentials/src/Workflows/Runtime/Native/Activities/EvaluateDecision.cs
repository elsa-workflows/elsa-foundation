using System.Text.Json.Nodes;

namespace Kernel.Native;

/// <summary>The optional shell port for an authorized evaluation against an exact published executable.</summary>
public interface INativeDecisions
{
    ValueTask<NativeDecisionResult> EvaluateAsync(NativeDecisionInvocation invocation, CancellationToken cancellationToken);
}

/// <summary>Plain inputs and the model's trusted start attribution for one decision invocation.</summary>
public sealed record NativeDecisionInvocation(string Artifact, string ExecutableSelection, string NodeId, string Tenant,
    string SubjectId, string Selection, JsonObject Inputs, int OperationBudget);

/// <summary>The decision result and its authored outcome, or an execution refusal.</summary>
public sealed record NativeDecisionResult(string Outcome, JsonNode? Value, ActivityFault? Fault = null);

/// <summary>Attribution selected at admission for an exact, authenticated workflow start.</summary>
internal sealed record ExactWorkflowStart(string Artifact, string ExecutableSelection, string Tenant, string SubjectId);

/// <summary>A registered leaf whose owning module consumes one bound JSON value under an exact workflow start.</summary>
internal interface IExactExecutableLeaf
{
    string RawInputKey { get; }

    ValueTask<Transition> ExecuteAsync(ExactWorkflowStart? start, string node, JsonNode? input, IServiceProvider services,
        CancellationToken cancellationToken);
}
