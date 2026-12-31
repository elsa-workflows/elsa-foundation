using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Serialization.Core;
using Elsa.Workflows.Publishing.Core.Models;

namespace Elsa.Agent.Design;

/// <summary>Compares an agent with its published version to find changes that need a new major version.</summary>
internal sealed class AgentCompatibility(
    IActivityDefinitionAuthoringStore? authoring = null,
    IActivityDefinitionVersionPublicationStore? publications = null)
{
    public async ValueTask<IReadOnlyList<ActivityVersionChange>> FindChangesAsync(ActivityTemplateCompilationRequest request, CancellationToken cancellationToken)
    {
        // Read only through this publication operation's selected scope. The generic publisher owns head CAS,
        // reviewed-content invalidation and all writes; an unknown baseline can never weaken compatibility.
        var unknownBaseline = authoring is null || publications is null;
        if (!unknownBaseline)
        {
            var state = await authoring!.FindAsync(request.DefinitionId, cancellationToken);
            if (state is { HeadVersionId: null } && state.DefinitionId == request.DefinitionId) return [];
            var previous = state?.HeadVersionId is { } head ? await publications!.FindAsync(head, cancellationToken) : null;
            if (previous is not null && previous.DefinitionId == request.DefinitionId && previous.DefinitionVersionId == state!.HeadVersionId &&
                previous.Provider is { } source && source.ProviderKey == AgentRuntimeIds.ProviderKey && AgentManifestReader.SupportedSchemas.Contains(source.SchemaVersion))
            {
                var before = AgentManifestReader.Read(previous.Provider, AgentDiagnostics.ProviderSubject, []);
                var after = AgentManifestReader.Read(request.Provider, AgentDiagnostics.ProviderSubject, []);
                if (before is not null && after is not null)
                {
                    if (AgentManifestReader.UsesControls(source, before) != AgentManifestReader.UsesControls(request.Provider, after))
                        return [Breaking("agent-invocation-controls", "AgentInvocationContractChanged", "The agent's native invocation controls or whole-result metadata changed.")];
                    if (SameConstraints(before.InputConstraints, after.InputConstraints) && SameConstraints(before.ResultConstraints, after.ResultConstraints)) return [];
                }
            }
        }
        return [Breaking("agent-json-constraints", "AgentJsonConstraintsChanged", unknownBaseline
            ? "The published agent JSON constraint baseline is unavailable; a breaking increment is required."
            : "Agent business JSON constraints changed; a breaking increment is required.")];
    }

    private static ActivityVersionChange Breaking(string key, string code, string message) =>
        new(key, ActivityVersionChangeArea.Contract, code, new(), null, null, ActivityVersionChangeImpact.Breaking, ActivityVersionBump.Major, message);

    private static bool SameConstraints(IReadOnlyDictionary<string, JsonElement> before, IReadOnlyDictionary<string, JsonElement> after) =>
        JsonCanonicalForm.Equals(JsonSerializer.SerializeToElement(before, JsonBaseline.Options), JsonSerializer.SerializeToElement(after, JsonBaseline.Options));
}
