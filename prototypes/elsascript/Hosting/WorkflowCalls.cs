using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace ElsaScript.Hosting;

// An application must opt in to sharing published contracts with a script author.
public sealed record WorkflowExposure(string Tenant, Func<string, bool> Allows);
public sealed record WorkflowApi(string Name, string[] Parameters, Signature Signature)
{
    public const string Key = "ElsaScript.Api.v1";
    public Dictionary<string, string> Metadata() => new() { [Key] = JsonSerializer.Serialize(this) };
}

public sealed partial class ScriptDirectory
{
    private readonly Dictionary<string, WorkflowReferencePin> referencesById = new(StringComparer.Ordinal);

    public WorkflowContract[] Contracts => Language.Exports.Where(x => x.Workflow != null)
        .Select(x => x.Workflow!).OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();

    public async Task<string> StartPublishedAsync(string id, JsonObject arguments, CancellationToken token = default)
    {
        var contract = Contracts.SingleOrDefault(x => x.Id == id)
            ?? throw new InvalidOperationException($"No visible publication of {id}.");
        var executable = await store.FindAsync(contract.ArtifactId, token);
        if (executable == null || executable.Identity != referencesById[id].Executable)
            throw new InvalidOperationException($"Publication of {id} is unavailable.");
        var parameters = contract.Parameters.Zip(contract.Signature.Inputs).ToDictionary(x => x.First, x => x.Second);
        return await StartAsync(new PublishedScript(executable, parameters), arguments, token);
    }

    private bool loaded;

    // One scoped catalog per authoring request. Running frames never rebuild this catalog.
    public async Task LoadWorkflowsAsync(CancellationToken token = default)
    {
        if (exposure == null || loaded) return;
        var now = DateTimeOffset.UtcNow;
        var live = new List<WorkflowExecutableSourceReference>();
        string? cursor = null;
        do
        {
            var page = await references.ListPageAsync(new(WorkflowExecutableReferenceScope.Published, true, now,
                continuationToken: cursor), token);
            live.AddRange(page.Items.Where(x => (x.TenantId == null || x.TenantId == exposure.Tenant) && exposure.Allows(x.DefinitionId)));
            cursor = page.NextContinuationToken;
        } while (cursor != null);
        var selected = new List<(WorkflowExecutable Child, WorkflowExecutableSourceReference Origin)>();
        foreach (var group in live.GroupBy(x => x.DefinitionId))
        {
            if (group.Select(x => x.ArtifactId).Distinct().Take(2).Count() != 1) continue;
            var origin = group.OrderByDescending(x => x.PublishedAt).ThenBy(x => x.SourceReferenceId, StringComparer.Ordinal).First();
            var child = await store.FindAsync(origin.ArtifactId, token);
            if (child == null || child.Identity.ArtifactId != origin.ArtifactId || child.Identity.DefinitionId != group.Key ||
                child.InputContract?.Version != WorkflowExecutableInputContract.CurrentVersion ||
                !child.CompatibilityMetadata.ContainsKey(WorkflowApi.Key)) continue;
            selected.Add((child, origin));
        }
        foreach (var (child, origin) in selected)
        {
            Language.Register(Describe(child).Export());
            referencesById.Add(child.Identity.DefinitionId, new(child.Identity, WorkflowExecutableSourceProvenance.From(origin)));
        }
        loaded = true;
    }
}

// Elsa owns the attached run, durable wait, cancellation and terminal receipt.
[Activity("ElsaScript.Call"), Elsa.Activities.Version("1.0.0"), ActivityOutcome("Done")]
public sealed class ScriptCall : StatefulActivity<RunEnded, bool, RunEnded>
{
    [ActivityInput(WorkflowReference = true), Required] public string Target { get; set; } = "";
    [ActivityInput, Required] public JsonElement Arguments { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, RunEnded? start) =>
        new(Suspend(true, Wait.ForRun(new(Target, JsonSerializer.SerializeToElement(new { arguments = Arguments })))));

    protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, bool state, RunEnded? child) =>
        new(child == null ? Fault("MissingChild", "Missing child receipt.") : Complete(child));
}
