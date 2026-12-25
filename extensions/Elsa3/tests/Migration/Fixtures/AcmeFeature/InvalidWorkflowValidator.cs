using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;

namespace Acme.Elsa3MigrationFixture;

/// <summary>Test-only: the design rule that the workflow definition <see cref="AcmeMigrationFixtureFeature.InvalidDefinition"/> names breaks.</summary>
internal sealed class InvalidWorkflowValidator(string definitionId) : IDraftValidator
{
    public ValueTask<IEnumerable<ValidationError>> Validate(IWorkflowDefinitionDraft draft, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IEnumerable<ValidationError>>(draft.WorkflowDefinitionId == definitionId
            ?
            [
                new("Workflow1:Write/inputs/text", "Acme/Unusual", "Acme finds this text unusual.") { Severity = ValidationSeverities.Warning },
                new("Workflow1:Write/inputs/text", "Acme/Refused", "Acme refuses this text.")
            ]
            : []);
}
