using System.Text.Json;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.DispatchWorkflow.Runtime.Models;
using Elsa.Activities.DispatchWorkflow.Runtime.Services;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.DispatchWorkflow.Design.Services;

/// <summary>
/// Resolves each literal DispatchWorkflow target to one exact live Published executable/source pin. A target given by an
/// expression gets no pin and no dependency: the node is marked, and the activity resolves it when the step runs
/// (spec 1255).
/// </summary>
public sealed class DispatchPinSource(
    IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
    IWorkflowExecutableStore executableStore,
    IWorkflowExecutableInputValidator inputValidator,
    TimeProvider timeProvider) : IExecutableCompilationSource, IExecutableNodeMetadataSource
{
    private static readonly JsonSerializerOptions SerializerOptions = new(Elsa.Serialization.Core.JsonBaseline.Options);
    private const string WorkflowDefinitionIdInput = "WorkflowDefinitionId";
    private const string InputsInput = "Inputs";

    public async ValueTask<IReadOnlyCollection<ExecutableNodeMetadataContribution>> GetMetadataAsync(
        ExecutableNodeMetadataContext context,
        CancellationToken cancellationToken = default)
    {
        var contribution = await GetContributionAsync(
            new ExecutableCompilationContext(context.Request, context.Source, context.RootActivity),
            cancellationToken);
        return contribution.NodeMetadata
            .Select(claim => new ExecutableNodeMetadataContribution(
                claim.ExecutableNodeId,
                claim.Key,
                claim.Value))
            .ToArray();
    }

    public async ValueTask<ExecutableCompilationContribution> GetContributionAsync(
        ExecutableCompilationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var dispatchNodes = context.RootActivity.DescendantsAndSelf()
            .Where(node => StringComparer.Ordinal.Equals(node.ActivityType, DispatchWorkflowConstants.ActivityType))
            .ToArray();
        if (dispatchNodes.Length == 0)
            return new ExecutableCompilationContribution();

        if (context.Request.Scope is not (WorkflowExecutableReferenceScope.Published or WorkflowExecutableReferenceScope.TestRun))
            throw new ArgumentException($"DispatchWorkflow is not supported in executable scope '{context.Request.Scope}'.");

        // Spec 1255 FR-004: the candidates of a literal target are the ones a computed target gets when the step runs,
        // read once per definition this workflow names.
        var now = timeProvider.GetUtcNow();
        var candidatesByDefinition = new Dictionary<string, IReadOnlyList<WorkflowExecutableSourceReference>>(StringComparer.Ordinal);
        var metadata = new List<ExecutableNodeMetadataClaim>(dispatchNodes.Length);
        var dependencies = new List<ExecutableDependencyClaim>(dispatchNodes.Length);

        foreach (var node in dispatchNodes.OrderBy(item => item.ExecutableNodeId, StringComparer.Ordinal))
        {
            if (ReadDefinitionId(node) is not { } definitionId)
            {
                // Spec 1255 FR-010: the target is chosen when the step runs, so nothing is resolved, checked or pinned here.
                metadata.Add(new ExecutableNodeMetadataClaim(
                    node.ExecutableNodeId,
                    DispatchWorkflowConstants.ComputedTargetMetadataKey,
                    DispatchWorkflowConstants.ComputedTargetMetadataValue));
                continue;
            }

            if (!candidatesByDefinition.TryGetValue(definitionId, out var candidates))
            {
                candidates = await DispatchTargetResolver.ListCandidatesAsync(
                    sourceReferenceStore, context.TenantId, definitionId, now, cancellationToken);
                candidatesByDefinition[definitionId] = candidates;
            }

            var resolution = await DispatchTargetResolver.ResolveAsync(
                candidates,
                executableStore,
                cancellationToken);
            switch (resolution.Refusal)
            {
                case DispatchTargetRefusal.NotPublished:
                    throw new WorkflowExecutableTargetNotPublishedException(node.ExecutableNodeId, definitionId,
                        $"DispatchWorkflow node '{node.ExecutableNodeId}' target '{definitionId}' must resolve to exactly one accessible live Published artifact.");
                case DispatchTargetRefusal.Ambiguous:
                    throw new ArgumentException($"DispatchWorkflow node '{node.ExecutableNodeId}' target '{definitionId}' must resolve to exactly one accessible live Published artifact.");
                case DispatchTargetRefusal.MissingExecutable:
                    throw new ArgumentException($"DispatchWorkflow node '{node.ExecutableNodeId}' target '{definitionId}' references missing executable '{resolution.ArtifactId}'.");
                case DispatchTargetRefusal.InconsistentExecutable:
                    throw new ArgumentException($"DispatchWorkflow node '{node.ExecutableNodeId}' target '{definitionId}' resolved inconsistent executable/source identity.");
                case DispatchTargetRefusal.RepublishNeeded:
                    throw new ArgumentException(
                        $"DispatchWorkflow node '{node.ExecutableNodeId}' target '{definitionId}' resolves a legacy executable that must be recompiled and republished.");
            }

            var executable = resolution.Executable!;
            var source = resolution.Source!;

            var (literalInputs, isComplete) = ReadInputs(node);
            var validation = isComplete
                ? inputValidator.Validate(executable.InputContract!, literalInputs, executable.ValuePolicies)
                : inputValidator.ValidateKnownInputs(executable.InputContract!, literalInputs, executable.ValuePolicies);
            if (!validation.IsValid)
            {
                throw new ArgumentException(
                    $"DispatchWorkflow node '{node.ExecutableNodeId}' target '{definitionId}' has invalid child inputs: " +
                    string.Join(" ", validation.Findings.Select(finding => finding.Message)));
            }

            var pin = new DispatchWorkflowPin(executable.Identity, WorkflowExecutableSourceProvenance.From(source));
            metadata.Add(new ExecutableNodeMetadataClaim(
                node.ExecutableNodeId,
                DispatchWorkflowConstants.PinnedTargetMetadataKey,
                JsonSerializer.Serialize(pin, SerializerOptions)));
            dependencies.Add(new ExecutableDependencyClaim(
                node.ExecutableNodeId,
                executable.Identity.ArtifactId,
                executable.Identity.ArtifactHash));
        }

        return new ExecutableCompilationContribution(metadata, dependencies);
    }

    /// <summary>The literal target, trimmed; null when the target is given by an expression (spec 1255 FR-001).</summary>
    private static string? ReadDefinitionId(ExecutableNode node)
    {
        var binding = node.InputBindings.GetValueOrDefault(WorkflowDefinitionIdInput);
        SecretBindingDiagnostics.ThrowIfSecretRead(binding, node.ExecutableNodeId, WorkflowDefinitionIdInput);
        if (binding is null)
            throw new ArgumentException($"DispatchWorkflow node '{node.ExecutableNodeId}' requires a WorkflowDefinitionId: the id of a workflow, or an expression that gives one.");
        if (binding.Source != RuntimeInputBindingSource.Literal)
            return null;
        if (binding.LiteralValue is not { ValueKind: JsonValueKind.String } literal ||
            string.IsNullOrWhiteSpace(literal.GetString()))
            throw new ArgumentException($"DispatchWorkflow node '{node.ExecutableNodeId}' requires a literal nonblank WorkflowDefinitionId.");

        return literal.GetString()!.Trim();
    }

    private static (IReadOnlyCollection<KeyValuePair<string, JsonElement>> Inputs, bool IsComplete) ReadInputs(
        ExecutableNode node)
    {
        if (!node.InputBindings.TryGetValue(InputsInput, out var binding))
            return ([], true);

        SecretBindingDiagnostics.ThrowIfSecretRead(binding, node.ExecutableNodeId, InputsInput);

        if (binding.Source != RuntimeInputBindingSource.Literal)
            return ([], false);

        if (binding.LiteralValue is not { } literal || literal.ValueKind == JsonValueKind.Null)
            return ([], true);
        if (literal.ValueKind != JsonValueKind.Object)
            throw new ArgumentException($"DispatchWorkflow node '{node.ExecutableNodeId}' literal Inputs value must be a JSON object.");

        return (
            literal.EnumerateObject()
                .Select(property => new KeyValuePair<string, JsonElement>(property.Name, property.Value.Clone()))
                .ToArray(),
            true);
    }
}
