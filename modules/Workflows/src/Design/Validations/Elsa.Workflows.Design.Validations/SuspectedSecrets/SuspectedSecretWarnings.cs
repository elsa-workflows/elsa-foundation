using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Design.Validations.Internal;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Design.Validations.SuspectedSecrets;

/// <summary>
/// Warns about each input, variable default and workflow input default that appears to hold a secret in plain text. A
/// warning never blocks publication, because <see cref="SuspectedSecretSearch"/> can be wrong. An input that its activity
/// declares a credential is left to <see cref="ICredentialLiteralValidator"/>, which refuses the value.
/// </summary>
internal sealed class SuspectedSecretWarnings(
    CatalogVersionResolver catalogResolver,
    IOptions<WorkflowDesignValidatorOptions> options,
    ActivityTreeWalker activityTreeWalker,
    IActivityStructureService activityStructureService) : IDraftValidator
{
    public const string Type = "Secrets/SuspectedPlainText";

    public async ValueTask<IEnumerable<ValidationError>> Validate(IWorkflowDefinitionDraft draft, CancellationToken cancellationToken)
    {
        var state = draft.State;
        var warnings = new List<ValidationError>();
        var variables = new List<VariableDefinition>();
        var nodes = activityTreeWalker.Walk(state.RootActivity, options.Value.MaxRecursionDepth).ToArray();

        foreach (var input in state.Inputs)
            Search($"{ValidationPaths.Workflow}/inputs/{input.ReferenceKey}", $"The default value of workflow input '{input.Name}'", input.DefaultValue, input.DefaultSyntax, input.Name);
        SearchVariables(ValidationPaths.Workflow, state.Variables);
        foreach (var node in nodes)
            SearchVariables(node.NodeId, activityStructureService.ProjectScopedVariables(node));

        foreach (var node in nodes)
        {
            var version = await catalogResolver.Find(node.ActivityVersionId, cancellationToken);
            var script = version is null ? null : ScriptInput.KeyOf(version);
            // A step that sets a variable has one value, and what it holds is told by the variable's name.
            var variable = node.Intrinsic?.Variable is { } target ? variables.FirstOrDefault(item => item.ReferenceKey == target.ReferenceKey) : null;

            foreach (var (path, input, ownDefinition) in activityTreeWalker.LocatedInputs(node))
            {
                var definition = ownDefinition ?? version?.Inputs.FirstOrDefault(item => item.ReferenceKey == input.ReferenceKey);
                if (definition?.IsCredential == true)
                    continue;

                var name = definition?.Name ?? input.ReferenceKey;
                // The script of a script activity is stored as a literal.
                var type = input.ReferenceKey == script ? "JavaScript" : input.Value?.ExpressionType;
                Search(path, $"Input '{name}' of activity '{node.NodeId}'", input.Value?.Value, type, variable?.Name ?? name);
            }
        }

        return warnings;

        void SearchVariables(string scope, IEnumerable<VariableDefinition> declared)
        {
            foreach (var variable in declared)
            {
                variables.Add(variable);
                Search($"{scope}/variables/{variable.Name}", $"The default value of variable '{variable.Name}'", variable.Default?.Value, variable.Default?.ExpressionType, variable.Name);
            }
        }

        void Search(string path, string subject, JsonElement? value, string? expressionType, string name)
        {
            if (value is not { } held || SuspectedSecretSearch.Find(held, expressionType, name) is not { Count: > 0 } kinds)
                return;
            warnings.Add(new ValidationError(path, Type,
                $"{subject} appears to hold a secret in plain text: {string.Join(", ", kinds.Select(Describe))}. " +
                "Everyone who can read the workflow can read it. Store it as a secret and use that here. If the value is not secret, ignore this warning.")
            {
                Severity = ValidationSeverities.Warning
            });
        }
    }

    private static string Describe(string kind) => kind switch
    {
        SuspectedSecretKinds.NamedValue => "a fixed value named after a credential",
        SuspectedSecretKinds.UrlLogin => "a URL with a user name and password",
        SuspectedSecretKinds.AuthorizationValue => "a fixed Bearer or Basic value",
        SuspectedSecretKinds.PrivateKey => "a private key",
        SuspectedSecretKinds.KnownFormat => "a value in the format of a well-known token",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };
}
