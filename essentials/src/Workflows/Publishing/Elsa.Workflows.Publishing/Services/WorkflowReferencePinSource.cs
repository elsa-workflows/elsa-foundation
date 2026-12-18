extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>Pins literal workflow-reference inputs through the same dependency graph as other published children.</summary>
internal sealed class WorkflowReferencePinSource(
    IWorkflowExecutableSourceReferenceReader references, IWorkflowExecutableStore executables, TimeProvider time,
    Contracts.IActivityRegistry? activities = null) : IExecutableCompilationSource
{
    private static readonly JsonSerializerOptions Json = new(Elsa.Serialization.Core.JsonBaseline.Options);

    public async ValueTask<ExecutableCompilationContribution> GetContributionAsync(ExecutableCompilationContext context,
        CancellationToken cancellationToken = default)
    {
        if (activities is null) return new();
        var metadata = new List<ExecutableNodeMetadataClaim>();
        var dependencies = new List<ExecutableDependencyClaim>();
        var pins = new Dictionary<string, WorkflowReferencePin>(StringComparer.Ordinal);
        var now = time.GetUtcNow();
        foreach (var node in context.RootActivity.DescendantsAndSelf())
        {
            if (activities.Find(node.ActivityType, node.ActivityTypeVersion) is not { } registration) continue;
            foreach (var input in registration.Descriptor.Inputs.Where(input => input.WorkflowReference))
            {
                if (!node.InputBindings.TryGetValue(input.Key, out var binding)) continue;
                SecretBindingDiagnostics.ThrowIfSecretRead(binding, node.ExecutableNodeId, input.Key);
                if (binding.Source != RuntimeInputBindingSource.Literal || binding.LiteralValue is null or { ValueKind: JsonValueKind.Null })
                    continue;
                var literal = binding.LiteralValue.Value;
                if (literal.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(literal.GetString()))
                    throw new ArgumentException($"Input '{input.Key}' on '{node.ExecutableNodeId}' must name a published workflow.");
                var definition = literal.GetString()!.Trim();
                if (!pins.TryGetValue(definition, out var pin))
                {
                    var candidates = await references.ListAllByDefinitionAsync(definition, WorkflowExecutableReferenceScope.Published,
                        liveOnly: true, now: now, cancellationToken);
                    var matching = candidates.Where(candidate => candidate.TenantId is null || candidate.TenantId == context.TenantId)
                        .OrderByDescending(candidate => candidate.PublishedAt).ThenBy(candidate => candidate.SourceReferenceId, StringComparer.Ordinal)
                        .ToArray();
                    if (matching.Select(candidate => candidate.ArtifactId).Distinct(StringComparer.Ordinal).ToArray() is not [var artifact])
                        throw new WorkflowExecutableTargetNotPublishedException(node.ExecutableNodeId, definition,
                            $"Input '{input.Key}' on '{node.ExecutableNodeId}' must resolve to one live published workflow.");
                    if (await executables.FindAsync(artifact, cancellationToken) is not { } child || child.Identity.ArtifactId != artifact ||
                        child.InputContract?.Version != WorkflowExecutableInputContract.CurrentVersion)
                        throw new ArgumentException($"Input '{input.Key}' on '{node.ExecutableNodeId}' requires a current published child executable.");
                    pin = new(child.Identity, WorkflowExecutableSourceProvenance.From(matching[0]));
                    pins.Add(definition, pin);
                }
                metadata.Add(new(node.ExecutableNodeId, WorkflowReferencePin.MetadataPrefix + input.Key, JsonSerializer.Serialize(pin, Json)));
                dependencies.Add(new(node.ExecutableNodeId, pin.Executable.ArtifactId, pin.Executable.ArtifactHash) { ReferenceInput = input.Key });
            }
        }
        return new(metadata, dependencies);
    }
}
