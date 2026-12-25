using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Primitives.Versioning;

namespace Innovation;

public sealed record ReleasedWorkflow(string Id, string Version, string File, string Entry, string Fingerprint,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkflowDependency[]? Dependencies = null);
public sealed record ReleaseManifest(string Format, string SourceCommit, string? ApplicationTag, ReleasedWorkflow[] Workflows);
public sealed record ReleaseRecord(int Sequence, string? Previous, string ArtifactSha256, ReleaseManifest Manifest);
public sealed record ReleasePlan(ReleaseRecord Record, byte[] Package, bool Replay);
public sealed record ReleaseSnapshot(string? Head, IReadOnlyList<ReleaseRecord> Records);

/// <summary>One writer policy per application. A provider must refuse publication against a stale snapshot.</summary>
public interface IReleaseHistory
{
    ReleaseSnapshot Read();
    void Publish(ReleaseRecord record);
}

/// <summary>Called only for new or changed workflows whose author omitted @version.</summary>
public interface IWorkflowVersionProvider
{
    string Next(Candidate candidate, ReleasedWorkflow? previous);
}

public sealed class NextMajorVersionProvider : IWorkflowVersionProvider
{
    public string Next(Candidate candidate, ReleasedWorkflow? previous)
    {
        if (previous == null) return "1.0.0";
        if (!SemVer.TryParse(previous.Version, out var latest) || latest.Major == int.MaxValue)
            throw new InvalidDataException($"Cannot increment {candidate.Id} from {previous.Version}.");
        return $"{latest.Major + 1}.0.0";
    }
}

internal static class ReleaseJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 512, AllowDuplicateProperties = false, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true
    };
}

public sealed record WorkflowPackage(ReleaseManifest Manifest, IReadOnlyDictionary<string, string> Sources)
{
    internal const string Format = "elsascript-release/1";
    public static WorkflowPackage Load(string path, string? expectedDigest = null)
    {
        var bytes = File.ReadAllBytes(path);
        if (expectedDigest != null && !string.Equals(WorkflowSources.Digest(bytes), expectedDigest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Package differs from the recorded artifact.");
        var package = JsonSerializer.Deserialize<WorkflowPackage>(bytes, ReleaseJson.Options)
            ?? throw new InvalidDataException("Empty package.");
        ReleasePlanner.Validate(package.Manifest);
        var actual = WorkflowSources.Discover(package.Sources);
        if (actual.Length != package.Manifest.Workflows.Length || actual.Zip(package.Manifest.Workflows).Any(pair =>
                pair.First.Id != pair.Second.Id || pair.First.File != pair.Second.File || pair.First.Entry != pair.Second.Entry ||
                pair.First.Fingerprint != pair.Second.Fingerprint ||
                !(pair.First.Dependencies ?? []).SequenceEqual(pair.Second.Dependencies ?? []) ||
                pair.First.Requested is { } requested && requested != pair.Second.Version))
            throw new InvalidDataException("Packaged source does not match the manifest.");
        return package;
    }
}

/// <summary>Transport-independent. A pipeline composing its own annotation can consume Manifest directly.</summary>
public static class ReleasePlanner
{
    public static ReleasePlan Plan(ReleaseSnapshot history, string commit, string? appTag,
        IReadOnlyDictionary<string, string> sources, IWorkflowVersionProvider? versions = null)
    {
        var files = sources.OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary();
        var candidates = WorkflowSources.Discover(files);
        var records = history.Records;
        var prior = records.FirstOrDefault(r => r.Manifest.SourceCommit == commit && r.Manifest.ApplicationTag == appTag);
        if (prior != null)
        {
            var replay = Pack(prior.Manifest, files);
            if (prior.ArtifactSha256 != WorkflowSources.Digest(replay))
                throw new InvalidDataException("Retry differs from the original release. Use the retained artifact.");
            return new(prior, replay, true);
        }
        if (appTag != null && records.Any(r => r.Manifest.ApplicationTag == appTag))
            throw new InvalidDataException($"Application tag {appTag} is already recorded at a different commit.");

        // Searching across all snapshots preserves the last version when an entry is removed and later restored.
        var latest = records.SelectMany(r => r.Manifest.Workflows).GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.Last());
        versions ??= new NextMajorVersionProvider();
        var workflows = candidates.Select(c => new ReleasedWorkflow(c.Id, Resolve(c, latest.GetValueOrDefault(c.Id), versions),
            c.File, c.Entry, c.Fingerprint, c.Dependencies)).ToArray();
        var manifest = new ReleaseManifest(WorkflowPackage.Format, commit, appTag, workflows);
        Validate(manifest);
        var package = Pack(manifest, files);
        return new(new(records.Count + 1, history.Head, WorkflowSources.Digest(package), manifest), package, false);
    }

    private static byte[] Pack(ReleaseManifest manifest, IReadOnlyDictionary<string, string> files) =>
        JsonSerializer.SerializeToUtf8Bytes(new WorkflowPackage(manifest, files), ReleaseJson.Options);

    internal static void Validate(ReleaseManifest manifest)
    {
        static bool Hex(string value, int length) => value.Length == length && value.All(char.IsAsciiHexDigit);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (manifest.Format != WorkflowPackage.Format || manifest.SourceCommit.Length is not (40 or 64) ||
            !manifest.SourceCommit.All(char.IsAsciiHexDigit) || manifest.Workflows.Length == 0 ||
            manifest.Workflows.Any(w => w == null || string.IsNullOrWhiteSpace(w.Id) || !seen.Add(w.Id) ||
                string.IsNullOrWhiteSpace(w.File) || string.IsNullOrWhiteSpace(w.Entry) ||
                !SemVer.TryParse(w.Version, out _) || !Hex(w.Fingerprint, 64)))
            throw new InvalidDataException("Invalid or unsupported release manifest.");
    }

    private static string Resolve(Candidate candidate, ReleasedWorkflow? last, IWorkflowVersionProvider versions)
    {
        if (last != null && last.Fingerprint == candidate.Fingerprint &&
            (candidate.Requested == null || candidate.Requested == last.Version)) return last.Version;
        var requested = candidate.Requested ?? versions.Next(candidate, last);
        if (!SemVer.TryParse(requested, out var next))
            throw new InvalidDataException($"Invalid semantic version for {candidate.Id}.");
        if (last == null || SemVer.TryParse(last.Version, out var previous) && next > previous) return requested;
        throw new InvalidDataException($"{candidate.File}: {candidate.Id} cannot use {requested}. " +
            $"Choose a version greater than {last.Version}, or omit @version for automatic numbering.");
    }
}
