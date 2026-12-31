using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Agent.JsonSchema;

namespace Elsa.Agent.Design;

/// <summary>Reads a saved agent manifest and checks everything that needs no model connection.</summary>
internal static class AgentManifestReader
{
    public static IReadOnlySet<string> SupportedSchemas { get; } =
        new HashSet<string>(StringComparer.Ordinal) { AgentRuntimeIds.ManifestSchema, AgentRuntimeIds.ContinuityManifestSchema };

    /// <summary>Whether a call of this agent may pass invocation options and returns its conversation.</summary>
    public static bool UsesControls(ActivityProviderManifest source, AgentManifest manifest) =>
        source.SchemaVersion == AgentRuntimeIds.ContinuityManifestSchema && manifest.AllowContinuity;

    public static AgentManifest? Read(ActivityProviderManifest source, ActivityDiagnosticSubject subject, List<ActivityDiagnostic> diagnostics)
    {
        if (source.ProviderKey != AgentRuntimeIds.ProviderKey || source.SchemaVersion is not (AgentRuntimeIds.ManifestSchema or AgentRuntimeIds.ContinuityManifestSchema))
        {
            diagnostics.Add(AgentDiagnostics.Problem("agent.manifest.schema", "The agent provider or manifest schema is unsupported.", subject));
            return null;
        }
        try { AgentJsonBounds.Check(source.Payload, 65_536, 2_048); }
        catch (AgentSchemaException)
        {
            diagnostics.Add(AgentDiagnostics.Problem("agent.manifest.bounds", "The agent manifest exceeds the bounded JSON profile.", subject));
            return null;
        }
        AgentManifest? manifest;
        try { manifest = source.Payload.Deserialize<AgentManifest>(AgentJson.ManifestOptions); }
        catch (JsonException) { manifest = null; }
        if (manifest is null)
        {
            diagnostics.Add(AgentDiagnostics.Problem("agent.manifest.invalid", "The saved agent configuration cannot be read.", subject));
            return null;
        }
        var invalid = false;
        void Refuse(string code)
        {
            invalid = true;
            var guidance = AgentDiagnostics.Public.Single(x => x.Code == code);
            diagnostics.Add(AgentDiagnostics.Problem(code, guidance.Message, subject, guidance.JsonPointer));
        }
        if (string.IsNullOrWhiteSpace(manifest.Instructions)) Refuse("agent.manifest.instructions");
        else if (manifest.Instructions.Length > 32_768) Refuse("agent.manifest.instructions-length");
        if (manifest.Model is null || string.IsNullOrWhiteSpace(manifest.Model.ProviderKey) || string.IsNullOrWhiteSpace(manifest.Model.ConnectionName) || string.IsNullOrWhiteSpace(manifest.Model.ModelId) ||
            manifest.Model.ProviderKey.Length > 128 || manifest.Model.ConnectionName.Length > 256 || manifest.Model.ModelId.Length > 256)
            Refuse("agent.manifest.model");
        if (manifest.Settings.ValueKind != JsonValueKind.Object) Refuse("agent.manifest.settings");
        if (manifest.InputConstraints is null || manifest.ResultConstraints is null) Refuse("agent.manifest.constraints");
        if (manifest.Limits is null) Refuse("agent.manifest.limits");
        else
        {
            if (manifest.Limits.MaximumModelCalls is < 1 or > 32) Refuse("agent.manifest.model-calls");
            if (manifest.Limits.TimeoutMilliseconds is < 1_000 or > 1_800_000) Refuse("agent.manifest.timeout");
            if (manifest.Limits.MaximumOutputTokens is <= 0) Refuse("agent.manifest.output-tokens");
        }
        return invalid ? null : manifest;
    }
}
