using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Primitives.Versioning;
using ElsaScript.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace ElsaScript.Remote;

/// <summary>Opt in by definition ID. Drafts require an independently configured shell and integrations.</summary>
public sealed record AuthoringOptions(string Database, IReadOnlySet<string> Managed, IServiceScopeFactory? Drafts = null);

internal sealed record SourceRequest(string Source, string? Entry);
internal sealed record PublishRequest(string? Source);
internal sealed record DraftRequest(JsonObject Inputs);

internal sealed class Authoring(AuthoringOptions options, IReadOnlyDictionary<string,string> packages,
    IReadOnlyDictionary<string,JsonObject> features)
{
    private readonly ProposalStore store = new(options.Database);

    public static string Entry(SourceRequest request, IReadOnlyDictionary<string,string> packages,
        IReadOnlyDictionary<string,JsonObject> features)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Source);
        var header = ScriptRequirements.Read(request.Source);
        foreach (var (name, version) in header.Packages)
            if (!packages.TryGetValue(name, out var installed) || installed != version)
                throw new ScriptError(header.Locations["package:" + name], $"Target does not provide {name} {version}.");
        foreach (var (name, settings) in header.Features)
            if (!features.TryGetValue(name, out var configured) || settings.Any(pair =>
                !configured.TryGetPropertyValue(pair.Key, out var value) || !JsonNode.DeepEquals(value, pair.Value)))
                throw new ScriptError(header.Locations["feature:" + name], $"Target does not provide the requested feature settings for {name}.");
        var declarations = Script.Declarations(request.Source).Values.ToArray();
        var candidates = declarations.Where(d => d.Id != null).ToArray();
        if (candidates.Length == 0) candidates = declarations;
        return request.Entry ?? (candidates.Length == 1 ? candidates[0].Name :
            throw new ArgumentException("Choose a workflow with --entry NAME."));
    }

    private void RequireManaged(string id)
    {
        if (!options.Managed.Contains(id)) throw new Conflict($"'{id}' is application-managed or outside the allowed definitions.");
    }

    public async Task<object> PreviewAsync(ScriptDirectory scripts, SourceRequest request, string author, CancellationToken token)
    {
        var entry = Entry(request, packages, features);
        var next = scripts.Compile(request.Source, entry);
        RequireManaged(next.Id);
        var current = (await scripts.PublicationsAsync(token)).SingleOrDefault(p => p.Contract.Id == next.Id);
        var previous = current?.Contract;
        var version = next.Executable.Identity.ArtifactVersion;
        if (previous != null && previous.ArtifactId != next.ArtifactId &&
            (!SemVer.TryParse(previous.Version, out var prior) || !SemVer.TryParse(version, out var after) || after <= prior))
            throw new Conflict($"Changed {next.Id} needs a version higher than {previous.Version}.");
        var bundle = await scripts.ExportDraftAsync(next, token);
        var bytes = bundle.Encode();
        var api = JsonSerializer.Deserialize<WorkflowApi>(next.Executable.CompatibilityMetadata[WorkflowApi.Key])!;
        var before = current?.Dependencies ?? [];
        var dependencies = next.Executable.Dependencies.Select(edge =>
            scripts.Contracts.Single(x => x.ArtifactId == edge.ArtifactId)).OrderBy(c => c.Id).ToArray();
        var comparison = JsonSerializer.SerializeToElement(new
        {
            inputsChanged = previous == null || !api.Parameters.SequenceEqual(previous.Parameters) ||
                JsonSerializer.Serialize(api.Signature.Inputs) != JsonSerializer.Serialize(previous.Signature.Inputs),
            outputChanged = previous == null || JsonSerializer.Serialize(api.Signature.Result) != JsonSerializer.Serialize(previous.Signature.Result),
            previous = previous == null ? null : new { previous.Parameters, previous.Signature },
            proposed = new { api.Parameters, api.Signature },
            previousPins = before.Select(d => new { d.Id, d.Version, d.ArtifactId }),
            pins = dependencies.Select(d => new { d.Id, d.Version, d.ArtifactId }),
            changes = Changes(current?.Source ?? "", request.Source)
        }, JsonSerializerOptions.Web);
        var proposal = new Proposal(author, DateTimeOffset.UtcNow, next.Id, entry, previous?.ArtifactId,
            previous?.Version, current?.Source, request.Source, next.ArtifactId, version, WorkflowBundle.Digest(bytes), comparison);
        return new { proposal = store.Save(proposal, bytes), review = proposal };
    }

    // One deterministic replacement range. No semantic guesses about what a change means.
    private static object Changes(string original, string source)
    {
        var a = original.Split('\n');
        var b = source.Split('\n');
        var start = 0;
        while (start < Math.Min(a.Length, b.Length) && a[start] == b[start]) start++;
        var end = 0;
        while (end < Math.Min(a.Length, b.Length) - start && a[^(end + 1)] == b[^(end + 1)]) end++;
        return new { line = start + 1, removed = a[start..^end], added = b[start..^end] };
    }

    public object Review(string id)
    {
        var selected = store.Read(id);
        RequireManaged(selected.Proposal.Definition);
        return new { proposal = selected.Id, review = selected.Proposal };
    }

    public object Audit(ScriptDirectory scripts) => new { releases = store.Audit(scripts.Contracts) };

    public async Task<object> DraftAsync(ScriptDirectory scripts, string id, JsonObject inputs, CancellationToken token)
    {
        if (options.Drafts == null) throw new Conflict("Draft execution is disabled on this target.");
        var selected = store.Read(id);
        await VerifyAsync(scripts, selected.Proposal, token);
        var run = await ReviewedScript.StartAsync(options.Drafts, selected.Bundle, inputs, token);
        return new { run, proposal = selected.Id, selected.Proposal.Artifact, draft = true };
    }

    public async Task<object> PublishAsync(ScriptDirectory scripts, string id, string? source, string publisher, CancellationToken token)
    {
        var selected = store.Read(id);
        var p = selected.Proposal;
        RequireManaged(p.Definition);
        if (source != null && source != p.Source) throw new Conflict("File changed after preview. Create a new proposal.");
        var audit = store.Audit(scripts.Contracts);
        var existing = audit.SingleOrDefault(x => x.Proposal == selected.Id);
        if (audit.Any(x => x.Proposal != selected.Id && x.Artifact == p.Artifact && x.State == "unconfirmed"))
            throw new Conflict("A publication of this artifact is pending. Reconcile its original proposal first.");
        if (existing?.State == "published") return new { release = existing, replayed = true };
        if (p.BaseArtifact == p.Artifact) throw new Conflict("This workflow is already published unchanged.");
        var validated = await VerifyAsync(scripts, p, token);
        var root = selected.Bundle.Artifacts.Single(x => x.Identity.ArtifactId == p.Artifact);
        store.Begin(selected.Id, p, publisher);
        await scripts.PublishAsync(new(root, validated.Parameters), token);
        store.Confirm(selected.Id);
        return new { release = store.Audit([]).Single(x => x.Proposal == selected.Id), replayed = false };
    }

    private async Task<PublishedScript> VerifyAsync(ScriptDirectory scripts, Proposal p, CancellationToken token)
    {
        RequireManaged(p.Definition);
        if (scripts.Contracts.SingleOrDefault(x => x.Id == p.Definition)?.ArtifactId != p.BaseArtifact)
            throw new Conflict("Stale proposal. The active publication changed. Preview again.");
        Entry(new(p.Source, p.Entry), packages, features);
        var validated = ReviewedScript.Check(scripts, p.Source, p.Entry, null, p.Artifact,
            () => new Conflict("Stale proposal. A dependency or contract changed. Preview again."));
        var bytes = (await scripts.ExportDraftAsync(validated, token)).Encode();
        if (WorkflowBundle.Digest(bytes) != p.BundleDigest)
            throw new Conflict("Stale proposal. The reviewed bundle changed.");
        return validated;
    }
}
