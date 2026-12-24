using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Decisions.Core;
using Elsa.Decisions.Workflows.Runtime;
using Elsa.Decisions.Workflows.Runtime.Activities;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Decisions.Workflows.Actor;

public sealed class ActorDecisionRunner(
    IWorkflowExecutableStore executables,
    IPersistenceAccessContextAccessor access,
    ICurrentSubjectPermissionAuthorizer authorization,
    IDecisionEvaluator evaluator)
{
    private static readonly JsonSerializerOptions InputJson = new()
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };
    private static readonly JsonSerializerOptions OutputJson = new(JsonSerializerDefaults.Web);

    internal async ValueTask<DecisionRunResult> EvaluateAsync(IActivityInvocationIdentity identity,
        string selection, JsonObject? input, int operationBudget, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (identity.Current is not { } invocation)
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
        Dictionary<string, DecisionValue>? inputs;
        try { inputs = (input ?? new JsonObject()).Deserialize<Dictionary<string, DecisionValue>>(InputJson); }
        catch (JsonException) { return InvalidInputs(); }
        if (inputs is null || inputs.Values.Any(value => value is null))
            return InvalidInputs();

        var result = evaluator.Evaluate(pin.Artifact, inputs, operationBudget, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var outcome = result.Status switch { "Success" => "Done", "NoMatch" => "NoMatch", "Cancelled" => "Cancelled", _ => "Refused" };
        return new(outcome, JsonSerializer.SerializeToNode(result, OutputJson));
    }

    private static DecisionRunResult InvalidPin() =>
        Refuse("decisions.invalid-pin", "The exact published decision or execution scope could not be verified.");

    private static DecisionRunResult InvalidInputs() =>
        Refuse("decisions.inputs-invalid", "Decision inputs must use the declared typed decision values.");

    private static DecisionRunResult Refuse(string code, string message) => new("Refused", null, new(code, message));
}

internal sealed record DecisionRunResult(string Outcome, JsonNode? Value, ActivityFault? Fault = null);
