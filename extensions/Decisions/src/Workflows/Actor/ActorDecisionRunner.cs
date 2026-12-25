using System.Text.Json;
using Elsa.Activities;
using Elsa.Decisions.Core;
using Elsa.Decisions.Workflows.Runtime;
using Elsa.Decisions.Workflows.Runtime.Activities;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Persistence.Core.Contracts;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Decisions.Workflows.Actor;

public sealed class ActorDecisionRunner(
    IWorkflowExecutableStore executables,
    IPersistenceAccessContextAccessor access,
    ICurrentSubjectPermissionAuthorizer authorization,
    IDecisionEvaluator evaluator)
{
    /// <summary>Returns the evaluation, or the reason why the decision cannot be evaluated for this invocation.</summary>
    internal async ValueTask<(DecisionEvaluation? Evaluation, ActivityFault? Refusal)> EvaluateAsync(ActivityInvocationIdentity? identity,
        string selection, IReadOnlyDictionary<string, DecisionValue> inputs, int operationBudget, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (identity is not { } invocation)
            return Refuse("decisions.authority-unavailable", "This decision requires an authenticated workflow start and an exact executable.");
        if (access.Current is not { AccessPolicy: Elsa.Persistence.Core.Models.PersistenceAccessPolicy.Ordinary,
                AcrossScopes: false, Scope.Value: var tenant } || tenant != invocation.TenantId)
            return InvalidPin();
        var executable = await executables.FindAsync(invocation.ArtifactId, cancellationToken);
        if (executable is null || executable.Identity.ArtifactId != invocation.ArtifactId ||
            executable.Identity.ArtifactHash != invocation.ArtifactHash ||
            !executable.NodesById.TryGetValue(invocation.NodeId, out var node) || node.ActivityType != EvaluateDecision.ActivityType ||
            ExecutableDecisionPinMetadata.Read(node.Metadata) is not { } serialized ||
            node.InputBindings.GetValueOrDefault(nameof(EvaluateDecision.Decision)) is not
                { Source: RuntimeInputBindingSource.Literal, LiteralValue: { ValueKind: JsonValueKind.String } authoredSelection })
            return InvalidPin();

        DecisionWorkflowPin pin;
        try { pin = DecisionWorkflowPin.Parse(serialized); }
        catch (DecisionInvocationException) { return InvalidPin(); }
        if (pin.TenantId != invocation.TenantId || pin.Selection != authoredSelection.GetString() || pin.Selection != selection)
            return InvalidPin();

        var grant = await authorization.AuthorizeAsync(new(invocation.TenantId, invocation.SubjectId, DecisionPermissions.Evaluate, pin.AssetId),
            cancellationToken);
        if (grant.Status == CurrentSubjectPermissionStatus.Unsupported)
            return Refuse("decisions.authority-unavailable", "Current decision execution authority cannot be verified.");
        if (grant.Status != CurrentSubjectPermissionStatus.Granted)
            return Refuse("decisions.forbidden", "The execution subject cannot evaluate this decision.");

        if (pin.RequiresInputVerification(node))
            return Refuse("decisions.republish-required", "Republish the workflow to verify the decision input sources.");

        var evaluation = evaluator.Evaluate(pin.Artifact, inputs, operationBudget, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return (evaluation, null);
    }

    private static (DecisionEvaluation?, ActivityFault?) InvalidPin() =>
        Refuse("decisions.invalid-pin", "The exact published decision or execution scope could not be verified.");

    private static (DecisionEvaluation?, ActivityFault?) Refuse(string code, string message) => (null, new(code, message));
}
