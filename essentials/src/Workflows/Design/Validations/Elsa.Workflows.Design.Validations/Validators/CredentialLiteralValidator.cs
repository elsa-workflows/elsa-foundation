using Elsa.Activities.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Design.Validations.Internal;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Design.Validations.Validators;

/// <summary>
/// The credential-literal rule. For every catalog-backed activity in the state (the root and
/// the nested ones a registered structure handler projects), reads each input the catalog version declares a credential
/// (<c>InputDefinition.IsCredential</c>) and refuses its binding unless <see cref="CredentialInputBinding.IsAccepted"/>
/// accepts it. Each finding is <see cref="CredentialLiteralFinding"/>'s, keyed by <c>{NodeId}/inputs/{ReferenceKey}</c>.
/// A state with a node whose argument list is missing is not judged: it returns only the
/// <c>Graph/MalformedArgumentList</c> findings, over the whole tree.
/// </summary>
/// <remarks>
/// <para>
/// Engine intrinsics have no catalog version, and a node whose version the catalog does not hold cannot be judged: both
/// are skipped, as <see cref="RequiredInputOutputValidator"/> skips them. <see cref="UnknownActivityVersionValidator"/>
/// reports the unresolvable node, and publication refuses it because it cannot compile it. Recurses through the iterative
/// <see cref="ActivityTreeWalker"/>; max depth is <see cref="WorkflowDesignValidatorOptions.MaxRecursionDepth"/> (the
/// malformed-list check walks the whole tree, as the validation gate does).
/// </para>
/// <para>
/// Registered as <see cref="ICredentialLiteralValidator"/>, which the admitting writers of workflow state take, and as an
/// <see cref="IDraftValidator"/>, so the draft's validation panel reports the same findings and file reconciliation, which
/// runs the whole <see cref="DraftValidationGate"/>, refuses them.
/// </para>
/// </remarks>
public sealed class CredentialLiteralValidator(
    CatalogVersionResolver catalogResolver,
    IOptions<WorkflowDesignValidatorOptions> options,
    ActivityTreeWalker activityTreeWalker
) : ICredentialLiteralValidator, IDraftValidator
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ValidationError>> Validate(WorkflowDefinitionState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        // Admission fails closed: a node whose argument list is missing cannot be checked, so the state is refused with
        // that finding instead (the validation gate reports the same one and runs no validator on such a tree).
        var malformed = activityTreeWalker.Walk(state.RootActivity, int.MaxValue).SelectMany(ActivityArgumentLists.Refusals).ToArray();
        if (malformed.Length > 0)
            return malformed;

        var findings = new List<ValidationError>();
        var catalogNodes = activityTreeWalker
            .Walk(state.RootActivity, options.Value.MaxRecursionDepth)
            .Where(node => node.Intrinsic is null);

        foreach (var node in catalogNodes)
            findings.AddRange(Refusals(node, await catalogResolver.Find(node.ActivityVersionId, cancellationToken)));

        return findings;
    }

    async ValueTask<IEnumerable<ValidationError>> IDraftValidator.Validate(IWorkflowDefinitionDraft draft, CancellationToken cancellationToken) =>
        await Validate(draft.State, cancellationToken);

    private static IEnumerable<ValidationError> Refusals(ActivityNode node, IActivityDefinitionVersion? version)
    {
        foreach (var input in version?.Inputs ?? [])
        {
            var state = node.Inputs.FirstOrDefault(candidate =>
                StringComparer.Ordinal.Equals(candidate.ReferenceKey, input.ReferenceKey));
            if (state is null)
                continue;

            if (input.IsCredential == true && !CredentialInputBinding.IsAccepted(isCredential: true, state))
                yield return CredentialLiteralFinding.For(node.NodeId, input.ReferenceKey, input.Name);

            if (!string.IsNullOrWhiteSpace(input.ConnectionType) && !ConnectionInputBinding.IsAccepted(state))
                yield return ConnectionLiteralFinding.For(node.NodeId, input.ReferenceKey, input.Name);
        }
    }
}
