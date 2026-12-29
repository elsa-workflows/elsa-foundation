using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;

namespace ElsaScript.Hosting;

public sealed record Publication(WorkflowContract Contract, string? Source, WorkflowContract[] Dependencies);

public sealed partial class ScriptDirectory
{
    internal static WorkflowContract Describe(WorkflowExecutable item)
    {
        var api = Api(item);
        var id = item.Identity;
        return new(id.DefinitionId, api.Name, id.ArtifactVersion, api.Parameters, api.Signature, id.ArtifactId, id.ArtifactHash);
    }

    // Follow the stored edges. A retained version may no longer be present in the authoring catalog.
    public async Task<Publication[]> PublicationsAsync(CancellationToken token = default)
    {
        var reports = new List<Publication>();
        var byArtifact = Contracts.ToDictionary(x => x.ArtifactId, StringComparer.Ordinal);
        foreach (var contract in Contracts)
        {
            var item = await ReadAsync(contract.ArtifactId, token);
            var dependencies = new List<WorkflowContract>();
            foreach (var edge in item.Dependencies)
            {
                if (!byArtifact.TryGetValue(edge.ArtifactId, out var pinned))
                {
                    pinned = Describe(await ReadAsync(edge.ArtifactId, token));
                    byArtifact.Add(edge.ArtifactId, pinned);
                }
                if (pinned.ArtifactHash != edge.ArtifactHash)
                    throw new InvalidDataException("The selected dependency differs from the stored edge.");
                dependencies.Add(pinned);
            }
            var source = item.RootActivity.ActivityType == "ElsaScript.Program"
                ? item.RootActivity.Structure!.Payload.GetProperty("source").GetString() : null;
            reports.Add(new(contract, source, dependencies.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray()));
        }
        return reports.ToArray();
    }
}
