using System.Text.Json;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.DispatchWorkflow.Design.Services;

/// <summary>
/// Checks the literal inputs of each Dispatch Workflow node against the input contract of the workflow it names, so a
/// wrong name or value is refused at publication. Publishing itself pins the workflow and refuses one that is not
/// published; a workflow given by an expression is only known when the step runs (spec 1255 FR-010).
/// </summary>
internal sealed class DispatchInputsCheck(
    IWorkflowExecutableSourceReferenceReader references,
    IWorkflowExecutableStore executables,
    IWorkflowExecutableInputValidator inputValidator,
    TimeProvider time) : IExecutableCompilationSource
{
    private const string TargetInput = nameof(Runtime.Activities.DispatchWorkflow.WorkflowDefinitionId);
    private const string InputsInput = nameof(Runtime.Activities.DispatchWorkflow.Inputs);

    public async ValueTask<ExecutableCompilationContribution> GetContributionAsync(ExecutableCompilationContext context,
        CancellationToken cancellationToken = default)
    {
        foreach (var node in context.RootActivity.DescendantsAndSelf().Where(node => node.ActivityType == DispatchWorkflowConstants.ActivityType))
        {
            if (node.InputBindings.GetValueOrDefault(TargetInput) is not
                    { Source: RuntimeInputBindingSource.Literal, LiteralValue: { ValueKind: JsonValueKind.String } target } ||
                await FindTargetAsync(target.GetString()!.Trim(), context.TenantId, cancellationToken) is not { InputContract: { } contract } child)
                continue;

            var (inputs, areAllKnown) = ReadInputs(node);
            var validation = areAllKnown
                ? inputValidator.Validate(contract, inputs)
                : inputValidator.ValidateKnownInputs(contract, inputs);
            if (!validation.IsValid)
                throw new ArgumentException($"Dispatch Workflow '{node.ExecutableNodeId}' passes invalid inputs to '{target.GetString()}': " +
                    string.Join(" ", validation.Findings.Select(finding => finding.Message)));
        }
        return new();
    }

    private async ValueTask<WorkflowExecutable?> FindTargetAsync(string definitionId, string? tenantId, CancellationToken cancellationToken)
    {
        var published = await references.ListAllByDefinitionAsync(definitionId, WorkflowExecutableReferenceScope.Published,
            liveOnly: true, now: time.GetUtcNow(), cancellationToken);
        var artifacts = published.Where(reference => reference.TenantId is null || reference.TenantId == tenantId)
            .Select(reference => reference.ArtifactId).Distinct(StringComparer.Ordinal).ToArray();
        return artifacts is [var artifact] ? await executables.FindAsync(artifact, cancellationToken) : null;
    }

    private static (IReadOnlyCollection<KeyValuePair<string, JsonElement>> Inputs, bool AreAllKnown) ReadInputs(ExecutableNode node)
    {
        if (!node.InputBindings.TryGetValue(InputsInput, out var binding))
            return ([], true);
        if (binding.Source != RuntimeInputBindingSource.Literal)
            return ([], false);
        return binding.LiteralValue switch
        {
            null or { ValueKind: JsonValueKind.Null } => ([], true),
            { ValueKind: JsonValueKind.Object } inputs =>
                ([.. inputs.EnumerateObject().Select(input => KeyValuePair.Create(input.Name, input.Value.Clone()))], true),
            _ => throw new ArgumentException($"The inputs of Dispatch Workflow '{node.ExecutableNodeId}' must be a JSON object.")
        };
    }
}
