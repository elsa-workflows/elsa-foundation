using System.Buffers;
using System.Text.Json;
using Elsa.Primitives.Versioning;

namespace Elsa.Activities.Design.Core.Reconciliation;

/// <summary>
/// Moves the activity versions a file pins to the ones a host has installed, by the rule of ADR 0101 section 1: same activity
/// type and major version, installed version the pinned one or later.
/// </summary>
/// <remarks>
/// A published workflow can also run on an older version, because it says what it uses of each activity. A file doesn't.
/// An activity type the registry does not know keeps its exact version. That is a reusable activity, whose version its
/// author chose, or an activity the host lacks, which validation reports.
/// </remarks>
public static class ActivityPins
{
    private const string PinMember = "activityVersionId";

    /// <summary>The members of a workflow, graph or activity that hold data and never an activity, whatever that data looks like.</summary>
    private static readonly HashSet<string> DataMembers = new(StringComparer.OrdinalIgnoreCase) { "inputs", "outputs", "variables" };

    /// <summary>
    /// Replaces the <c>activityVersionId</c> of every activity in <paramref name="json"/>, at any depth, and lists the pins
    /// that no installed version satisfies. Those stay as they are, and so does the text of every other value.
    /// </summary>
    public static ActivityPinResolution MoveToInstalled(JsonElement json, IActivityRegistry? registry)
    {
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        var unresolved = new List<UnresolvedActivityPin>();
        var pins = Pins(json).ToHashSet(StringComparer.Ordinal);
        if (pins.Count == 0 || registry is null)
            return new(json, false, unresolved);

        // The catalog lists only these, and a registry with activity sources reads them again on every Find.
        var installed = new ActivityRegistry(registry.All.Where(item => item.Descriptor.Presentation.IsDiscoverable));
        foreach (var pin in pins)
        {
            if (!ActivityCatalogStableIds.TryParseVersionId(pin, out var type, out var version))
                continue;

            var versions = installed.All.Where(item => item.Descriptor.Type == type).Select(item => item.Descriptor.Version).ToArray();
            if (versions.Length == 0)
                continue;

            if (installed.Find(type, version.ToString()) is not { } match ||
                !SemVer.TryParse(match.Descriptor.Version, out var found) || found < version)
                unresolved.Add(new(type, version.ToString(), versions));
            else if (ActivityCatalogStableIds.VersionId(type, match.Descriptor.Version) is { } id && id != pin)
                replacements[pin] = id;
        }

        return new(replacements.Count == 0 ? json : Replace(json, replacements), replacements.Count > 0, unresolved);
    }

    /// <summary>Whether <paramref name="stored"/>, which has the same activities, meets every version that <paramref name="json"/> pins.</summary>
    public static bool AreMetBy(JsonElement json, JsonElement stored) =>
        Pins(json).Zip(Pins(stored)).All(pin => pin.First == pin.Second ||
            ActivityCatalogStableIds.TryParseVersionId(pin.First, out _, out var asked) &&
            ActivityCatalogStableIds.TryParseVersionId(pin.Second, out _, out var kept) && asked <= kept);

    private static IEnumerable<string> Pins(JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.Object => json.EnumerateObject().Where(member => !DataMembers.Contains(member.Name))
            .OrderBy(member => member.Name, StringComparer.OrdinalIgnoreCase)
            .SelectMany(member => IsPin(member) ? [member.Value.GetString()!] : Pins(member.Value)),
        JsonValueKind.Array => json.EnumerateArray().SelectMany(Pins),
        _ => []
    };

    private static bool IsPin(JsonProperty member) =>
        member.Value.ValueKind == JsonValueKind.String && StringComparer.OrdinalIgnoreCase.Equals(member.Name, PinMember);

    private static JsonElement Replace(JsonElement json, Dictionary<string, string> replacements)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
            Write(writer, json, replacements);
        return JsonElement.Parse(buffer.WrittenSpan);
    }

    private static void Write(Utf8JsonWriter writer, JsonElement json, Dictionary<string, string> replacements)
    {
        switch (json.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var member in json.EnumerateObject())
                {
                    writer.WritePropertyName(member.Name);
                    if (IsPin(member) && replacements.TryGetValue(member.Value.GetString()!, out var id))
                        writer.WriteStringValue(id);
                    else if (DataMembers.Contains(member.Name))
                        writer.WriteRawValue(member.Value.GetRawText(), skipInputValidation: true);
                    else
                        Write(writer, member.Value, replacements);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in json.EnumerateArray())
                    Write(writer, item, replacements);
                writer.WriteEndArray();
                break;
            default:
                writer.WriteRawValue(json.GetRawText(), skipInputValidation: true);
                break;
        }
    }
}

/// <param name="Json">The content with the installed versions.</param>
/// <param name="Changed">Whether <paramref name="Json"/> differs from what was read.</param>
/// <param name="Unresolved">The pins that no installed version satisfies.</param>
public sealed record ActivityPinResolution(JsonElement Json, bool Changed, IReadOnlyList<UnresolvedActivityPin> Unresolved);

/// <summary>A pinned activity version that this host, which has other versions of the activity, cannot run.</summary>
public sealed record UnresolvedActivityPin(string ActivityTypeKey, string Version, IReadOnlyList<string> InstalledVersions);
