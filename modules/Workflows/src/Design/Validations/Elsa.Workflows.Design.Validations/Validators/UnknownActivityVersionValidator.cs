using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Design.Validations.Internal;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Design.Validations.Validators;

/// <summary>
/// Baseline validator. For every catalog-backed activity in the
/// Draft (root + nested), resolves the node's <c>ActivityVersionId</c> via
/// <see cref="CatalogVersionResolver"/> and emits a <see cref="ValidationError"/> when it does not
/// resolve. Engine intrinsics are excluded because they deliberately have no catalog version.
/// Referencing a nonexistent catalog activity version is a compile error the author must see in
/// the designer: without this validator the catalog's throwing Get contract faults the whole
/// validation gate with an opaque, node-anonymous exception (fail-closed, but undiagnosable at
/// the offending node).
/// </summary>
/// <remarks>
/// A draft referencing an activity from an uninstalled package carries this error (and cannot
/// promote) until the package is reinstalled — intended semantics.
/// Other catalog-consulting validators (<see cref="RequiredInputOutputValidator"/>)
/// skip the unresolvable node — this validator owns the report. Recurses via the iterative
/// <see cref="ActivityTreeWalker"/>; max depth is
/// <see cref="WorkflowDesignValidatorOptions.MaxRecursionDepth"/>.
/// </remarks>
internal sealed class UnknownActivityVersionValidator(
    CatalogVersionResolver catalogResolver,
    IOptions<WorkflowDesignValidatorOptions> options,
    ActivityTreeWalker activityTreeWalker
) : IDraftValidator
{
    public async ValueTask<IEnumerable<ValidationError>> Validate(IWorkflowDefinitionDraft draft, CancellationToken cancellationToken)
    {
        var maxDepth = options.Value.MaxRecursionDepth;
        var errors = new List<ValidationError>();

        foreach (var node in activityTreeWalker.Walk(draft.State.RootActivity, maxDepth))
        {
            // Engine intrinsics are authored graph nodes, but deliberately have no persisted
            // activity-catalog version. Their shape is validated by intrinsic-specific validation
            // and compilation.
            if (node.Intrinsic is not null)
                continue;

            if (await catalogResolver.Find(node.ActivityVersionId, cancellationToken) is not null)
                continue;

            errors.Add(new ValidationError(
                Path: node.NodeId,
                Type: ValidationCategories.UnknownActivityVersion,
                Message: $"Activity '{node.NodeId}' uses '{node.ActivityVersionId}', which this host does not have. " +
                         "Install the package that contains it. If it is a reusable activity, download it in Studio on a host that has it and add the file to this host's JSON activity files, or publish it here with the same type key and version."
            ));
        }

        return errors;
    }
}
