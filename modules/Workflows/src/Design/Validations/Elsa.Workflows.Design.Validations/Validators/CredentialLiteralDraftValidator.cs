using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;

namespace Elsa.Workflows.Design.Validations.Validators;

/// <summary>
/// Reports the host's credential-literal rule, the default or its replacement, in draft validation. The validation panel
/// and file reconciliation then judge a state by the same rule as every other writer of workflow state.
/// </summary>
internal sealed class CredentialLiteralDraftValidator(ICredentialLiteralValidator credentialLiterals) : IDraftValidator
{
    /// <inheritdoc />
    public async ValueTask<IEnumerable<ValidationError>> Validate(IWorkflowDefinitionDraft draft, CancellationToken cancellationToken) =>
        await credentialLiterals.Validate(draft.State, cancellationToken);
}
