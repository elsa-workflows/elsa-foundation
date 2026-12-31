using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Primitives.Versioning;
using Elsa.Serialization.Core;

namespace Elsa.Activities.Design.Core.Models;

/// <summary>
/// What Studio shows of an activity version and no run depends on: labels, help texts, editors, options, the icon and the
/// palette hints. The credential names that saving refuses are here too, so that adding one needs no new activity version.
/// The rest is the version's contract, which its hash covers and which never changes.
/// </summary>
internal static class ActivityVersionPresentation
{
    /// <summary>The design facet that names the builds the presentation comes from.</summary>
    public const string BuildFacetKind = "elsa.activity-presentation-build";

    private const string PaletteFacetKind = "elsa.activity-palette";

    public static InputDefinition Remove(InputDefinition input) => input with
    {
        DisplayName = string.Empty,
        Category = null,
        IsBrowsable = null,
        Description = null,
        Order = 0,
        UiHint = null,
        PropertyInfo = null,
        UISpecifications = null,
        Tier = null,
        CredentialKeys = null,
        // A password box also makes the value a secret, so that part of the hint belongs to the contract.
        IsSensitive = input.HidesValue() ? true : null
    };

    public static OutputDefinition Remove(OutputDefinition output) => output with
    {
        DisplayName = string.Empty,
        Category = null,
        IsBrowsable = null,
        Description = null,
        Order = 0,
        UiHint = null,
        PropertyInfo = null,
        UISpecifications = null
    };

    public static IEnumerable<ActivityDesignFacet> Remove(IEnumerable<ActivityDesignFacet> facets) => facets
        .Where(facet => facet.Kind is not (ActivityIconName.FacetKind or PaletteFacetKind or BuildFacetKind))
        .Select(facet => ActivityStructureDesignFacetReader.TryReadContract(facet, out _) ? RemoveSlotLabels(facet) : facet);

    /// <summary>The contract of a publication, which repeats the labels and editors, with those of <paramref name="version"/>.</summary>
    public static ActivityContract Show(ActivityContract contract, IActivityDefinitionVersion version) => contract with
    {
        Inputs = [.. contract.Inputs.Zip(version.Inputs, (input, shown) => input with
        {
            DisplayName = shown.DisplayName,
            Description = shown.Description,
            Category = shown.Category,
            Order = shown.Order,
            UiHint = shown.UiHint,
            UiSpecifications = shown.UISpecifications
        })],
        Outputs = [.. contract.Outputs.Zip(version.Outputs, (output, shown) => output with
        {
            DisplayName = shown.DisplayName,
            Description = shown.Description,
            Category = shown.Category,
            Order = shown.Order,
            UiHint = shown.UiHint,
            UiSpecifications = shown.UISpecifications
        })]
    };

    /// <summary>
    /// The facet that says which builds the presentation comes from: their versions without build metadata, the most
    /// significant one first.
    /// </summary>
    public static ActivityDesignFacet BuildFacet(IEnumerable<string> versions) =>
        new(BuildFacetKind, "1", JsonSerializer.SerializeToElement(new { versions }, JsonBaseline.Options));

    /// <summary>
    /// Whether <paramref name="incoming"/>, which has the contract of <paramref name="stored"/>, has another presentation that
    /// does not come from an older build. So hosts of two builds that share a database don't undo each other's labels.
    /// </summary>
    public static bool Replaces(IActivityDefinitionVersion incoming, IActivityDefinitionVersion stored) =>
        !JsonCanonicalForm.Equals(Presentation(incoming), Presentation(stored)) &&
        Builds(incoming).Zip(Builds(stored), (left, right) => left.CompareTo(right)).FirstOrDefault(order => order != 0) >= 0;

    private static JsonElement Presentation(IActivityDefinitionVersion version) =>
        JsonSerializer.SerializeToElement(new { version.Inputs, version.Outputs, version.DesignFacets }, JsonBaseline.Options);

    private static IEnumerable<SemVer> Builds(IActivityDefinitionVersion version)
    {
        if (version.DesignFacets.FirstOrDefault(facet => facet.Kind == BuildFacetKind) is not { } facet)
            yield break;
        foreach (var item in facet.Payload.GetProperty("versions").EnumerateArray())
            yield return SemVer.TryParse(item.GetString(), out var build) ? build : default;
    }

    private static ActivityDesignFacet RemoveSlotLabels(ActivityDesignFacet facet)
    {
        var payload = JsonObject.Create(facet.Payload)!;
        foreach (var slot in payload["slots"]!.AsArray().OfType<JsonObject>())
            slot.Remove("displayName");
        return new(facet.Kind, facet.SchemaVersion, JsonSerializer.SerializeToElement(payload));
    }
}
