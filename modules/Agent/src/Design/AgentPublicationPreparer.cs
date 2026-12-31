using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Agent.Core.ModelClients;
using Elsa.Agent.JsonSchema;
using Elsa.Serialization.Core;

namespace Elsa.Agent.Design;

/// <summary>Checks an agent against its contract and the selected model, and builds what its publication stores.</summary>
internal sealed class AgentPublicationPreparer(
    AgentSchemaCompiler schemas,
    AgentSchemaValidator validator,
    IEnumerable<IAgentModelCapabilitiesSource> models)
{
    public async ValueTask<AgentPreparation> PrepareAsync(ActivityProviderManifest source, ActivityContract contract, ActivityDiagnosticSubject subject, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new List<ActivityDiagnostic>();
        var manifest = AgentManifestReader.Read(source, subject, diagnostics);
        if (manifest is null) return new(null, diagnostics);
        var controls = AgentManifestReader.UsesControls(source, manifest);
        if (source.SchemaVersion == AgentRuntimeIds.ContinuityManifestSchema)
            diagnostics.AddRange(AgentControlContract.Validate(contract, controls).Select(x => AgentDiagnostics.Problem(x.Code, x.Message, subject, x.Path)));
        if (diagnostics.Count != 0) return new(null, diagnostics);

        // The conversation input and output belong to Elsa, so the model never sees them.
        var businessContract = controls
            ? contract with
            {
                Inputs = contract.Inputs.Where(x => !AgentControlContract.IsInput(x)).ToArray(),
                Outputs = contract.Outputs.Where(x => !AgentControlContract.IsOutput(x)).ToArray()
            }
            : contract;
        if (contract.Outcomes.Count != 1 || !AgentOutcome.IsDone(contract.Outcomes[0]))
            diagnostics.Add(AgentDiagnostics.Problem("agent.contract.outcome", "An agent exposes the single Done outcome.", subject));
        if (contract.Outputs.Any(x => x.Name == "$" || x.ReferenceKey == "$result"))
            diagnostics.Add(AgentDiagnostics.Problem("agent.contract.reserved", "An agent output cannot use the reserved whole-result selector.", subject));
        var schema = schemas.Compile(businessContract, manifest);
        diagnostics.AddRange(schema.Problems.Select(x => AgentDiagnostics.Problem(x.Code, x.Message, subject, x.Path)));
        if (schema.Inputs is not null)
            foreach (var input in businessContract.Inputs.Where(x => x.Default is not null))
                if (!IsValidDefault(input, input.Default!, schema.Inputs))
                    diagnostics.Add(AgentDiagnostics.Problem("agent.contract.default", "An input default must be a literal value satisfying its schema and native type.", subject));
        if (diagnostics.Count != 0) return new(null, diagnostics);

        var capabilities = await CheckModelAsync(manifest, schema.Result!, subject, diagnostics, cancellationToken);
        if (capabilities is null || diagnostics.Count != 0) return new(null, diagnostics);
        return new(new(manifest.Instructions, manifest.Model, manifest.Settings.Clone(), schema.Inputs!.Schema.Clone(), schema.Result!.Schema.Clone(),
            capabilities.Fingerprint, AgentRuntimeIds.SchemaProfile, manifest.Limits, manifest.AllowContinuity)
            { InvocationControlsProfile = controls ? AgentInvocationControls.Profile : null }, diagnostics);
    }

    private bool IsValidDefault(ActivityInputContract input, ActivityInputDefault value, PreparedAgentSchema inputs)
    {
        var member = validator.Prepare(inputs.Schema.GetProperty("properties").GetProperty(input.Name));
        var wrapped = JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement> { [input.Name] = value.Value }, JsonBaseline.Options);
        return StringComparer.OrdinalIgnoreCase.Equals(value.Syntax, "Literal") && member.Schema is not null &&
            member.Schema.Validate(value.Value).Count == 0 &&
            AgentWireTypes.Validate(wrapped, [new(input.Name, input.Type.Alias, input.Type.CollectionKind, input.IsRequired, input.IsNullable)]).Count == 0;
    }

    private async ValueTask<AgentModelCapabilities?> CheckModelAsync(AgentManifest manifest, PreparedAgentSchema result,
        ActivityDiagnosticSubject subject, List<ActivityDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        var owners = models.Where(x => x.ProviderKey == manifest.Model.ProviderKey).ToArray();
        if (owners.Length != 1)
        {
            diagnostics.Add(AgentDiagnostics.Problem("agent.model.provider", "The selected model provider must have exactly one registered owner.", subject, "/model/providerKey"));
            return null;
        }
        AgentModelCapabilities capabilities;
        bool supportsResult;
        try
        {
            capabilities = await owners[0].GetCapabilitiesAsync(manifest.Model, cancellationToken);
            supportsResult = await owners[0].SupportsResultSchemaAsync(manifest.Model, result.Schema, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            diagnostics.Add(AgentDiagnostics.Problem("agent.model.unavailable", "Current authorized model metadata is unavailable.", subject, "/model"));
            return null;
        }
        if (string.IsNullOrWhiteSpace(capabilities.Fingerprint) || !capabilities.SupportsJsonSchema || !supportsResult || capabilities.MaximumOutputTokens < 1 ||
            manifest.Limits.MaximumOutputTokens is { } tokens && tokens > capabilities.MaximumOutputTokens)
            diagnostics.Add(AgentDiagnostics.Problem("agent.model.capability", "The selected model cannot satisfy the published JSON result or token limit.", subject, "/model"));
        var settings = validator.Prepare(capabilities.SettingsSchema);
        if (settings.Schema is null || settings.Schema.Validate(manifest.Settings).Count != 0)
            diagnostics.Add(AgentDiagnostics.Problem("agent.model.settings", "Model settings do not satisfy the selected provider's current schema.", subject, "/settings"));
        return capabilities;
    }
}
