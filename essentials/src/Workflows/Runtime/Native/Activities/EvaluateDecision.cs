using System.Text.Json.Nodes;

namespace Kernel.Native;

/// <summary>The optional shell port for an authorized evaluation against an exact published executable.</summary>
public interface INativeDecisions
{
    ValueTask<NativeDecisionResult> EvaluateAsync(NativeDecisionInvocation invocation, CancellationToken cancellationToken);
}

/// <summary>Evaluates a decision using the authority selected for this activity invocation.</summary>
public interface IInvocationDecisionEvaluator
{
    ValueTask<NativeDecisionResult> EvaluateAsync(string selection, JsonObject? inputs, int operationBudget,
        CancellationToken cancellationToken);
}

/// <summary>Plain inputs and the model's trusted start attribution for one decision invocation.</summary>
public sealed record NativeDecisionInvocation(string Artifact, string ExecutableSelection, string NodeId, string Tenant,
    string SubjectId, string Selection, JsonObject Inputs, int OperationBudget);

/// <summary>The decision result and its authored outcome, or an execution refusal.</summary>
public sealed record NativeDecisionResult(string Outcome, JsonNode? Value, ActivityFault? Fault = null);

/// <summary>Attribution selected at admission for an exact, authenticated workflow start.</summary>
internal sealed record ExactWorkflowStart(string Artifact, string ExecutableSelection, string Tenant, string SubjectId);
