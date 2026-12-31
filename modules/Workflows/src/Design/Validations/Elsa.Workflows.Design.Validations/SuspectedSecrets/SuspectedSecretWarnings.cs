using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Design.Validations.Core.SuspectedSecrets;
using Elsa.Workflows.Design.Validations.Internal;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Design.Validations.SuspectedSecrets;

/// <summary>
/// Warns about each input, variable default and workflow input default that appears to hold a secret in plain text. A
/// warning never blocks publication, because <see cref="SuspectedSecretSearch"/> can be wrong. An input that its activity
/// declares a credential, and a map with a key that it declares one, are left to <see cref="ICredentialLiteralValidator"/>,
/// which refuses them.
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
        var variableNames = new Dictionary<(string Scope, string ReferenceKey), string>();
        var nodes = activityTreeWalker.Walk(state.RootActivity, options.Value.MaxRecursionDepth).ToArray();

        foreach (var input in state.Inputs)
            Search($"{ValidationPaths.Workflow}/inputs/{input.ReferenceKey}", $"The default value of workflow input '{input.Name}'", input.DefaultValue, input.DefaultSyntax, input.Name);
        SearchVariables(VariableReference.WorkflowScopeId, ValidationPaths.Workflow, state.Variables);
        foreach (var node in nodes)
            SearchVariables(node.NodeId, node.NodeId, activityStructureService.ProjectScopedVariables(node));

        foreach (var node in nodes)
        {
            var version = await catalogResolver.Find(node.ActivityVersionId, cancellationToken);
            var script = version is null ? null : ScriptInput.KeyOf(version);
            var target = TargetName(node);

            foreach (var (path, input, ownDefinition) in activityTreeWalker.LocatedInputs(node))
            {
                var definition = ownDefinition ?? version?.Inputs.FirstOrDefault(item => item.ReferenceKey == input.ReferenceKey);
                if (definition is not null && (definition.IsCredential == true || CredentialLiteralFinding.Find(node.NodeId, definition, input).Any()))
                    continue;

                var name = definition?.Name ?? input.ReferenceKey;
                // The script of a script activity is stored as a literal.
                var type = input.ReferenceKey == script ? "JavaScript" : input.Value?.ExpressionType;
                Search(path, $"Input '{name}' of activity '{node.NodeId}'", input.Value?.Value, type, input.ReferenceKey == "value" ? target ?? name : name);
            }
        }

        return warnings;

        // The name of the variable or output that an engine step sets: it tells what the step's value holds.
        string? TargetName(ActivityNode node) => node.Intrinsic switch
        {
            { Variable: { } variable } => variableNames.GetValueOrDefault((variable.IsWorkflowScope ? VariableReference.WorkflowScopeId : variable.DeclaringScopeId!, variable.ReferenceKey)),
            { Kind: AuthoredWorkflowIntrinsicKind.SetOutput } => node.Inputs.FirstOrDefault(input => input.ReferenceKey == "name")?.Value?.Value is { ValueKind: JsonValueKind.String } name ? LenientJson.Text(name) : null,
            _ => null
        };

        void SearchVariables(string scope, string path, IEnumerable<VariableDefinition> declared)
        {
            foreach (var variable in declared)
            {
                variableNames.TryAdd((scope, variable.ReferenceKey), variable.Name);
                Search($"{path}/variables/{variable.Name}", $"The default value of variable '{variable.Name}'", variable.Default?.Value, variable.Default?.ExpressionType, variable.Name);
            }
        }

        void Search(string path, string subject, JsonElement? value, string? expressionType, string name)
        {
            if (value is not { } held || SuspectedSecretSearch.Find(held, expressionType, name) is not { Count: > 0 } kinds)
                return;
            warnings.Add(new ValidationError(path, Type,
                $"{subject} appears to hold a secret in plain text: {string.Join(", ", kinds.Select(Describe))}. " +
                "Everyone who can read the workflow can read it. Take it out, and bind a stored secret directly to the activity input that needs it. If the value is not secret, ignore this warning.")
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
