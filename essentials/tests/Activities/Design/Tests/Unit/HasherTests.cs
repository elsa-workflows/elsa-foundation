using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Services;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Xunit;

namespace Elsa.Activities.Design.Tests.Unit;

/// <summary>
/// IActivityDefinitionHasher behaviour. Determinism, property-order independence,
/// and exclusion of fields that would defeat the hash's purpose.
/// </summary>
public sealed class HasherTests
{
    [Fact]
    public void Hash_IsDeterministic_AcrossInvocations()
    {
        var hasher = new DefaultActivityDefinitionHasher();
        var (def, ver) = MakeFixture();

        var h1 = hasher.Hash(def, ver);
        var h2 = hasher.Hash(def, ver);

        Assert.Equal(h1, h2);
    }

    [Fact]
    public void Hash_IsStable_AcrossSourceProvenanceDifferences()
    {
        // The hasher excludes provenance (SourceKind/SourceId) — two versions that differ ONLY in
        // where they came from must hash to the same value, otherwise idempotency breaks (re-sourcing
        // the same activity would generate a fresh hash and trigger a rewrite).
        var hasher = new DefaultActivityDefinitionHasher();
        var (def, _) = MakeFixture();

        var verA = NewVersion(def, sourceKind: "CLR", sourceId: "folder-a");
        var verB = NewVersion(def, sourceKind: "Json", sourceId: "catalog-b");

        Assert.Equal(hasher.Hash(def, verA), hasher.Hash(def, verB));
    }

    [Fact]
    public void A_renamed_activity_keeps_the_hash_of_its_published_versions()
    {
        var hasher = new DefaultActivityDefinitionHasher();
        var (original, ver) = MakeFixture(displayName: "Original");
        var (renamed, _) = MakeFixture(displayName: "Changed");

        Assert.Equal(hasher.Hash(original, ver), hasher.Hash(renamed, ver));
    }

    [Fact]
    public void Hash_Changes_WhenDesignFacetPayloadChanges()
    {
        var hasher = new DefaultActivityDefinitionHasher();
        var (def, _) = MakeFixture();

        var verA = NewVersion(def, designFacets:
        [
            Facet("elsa.test.shape", """{ "value": "A" }""")
        ]);
        var verB = NewVersion(def, designFacets:
        [
            Facet("elsa.test.shape", """{ "value": "B" }""")
        ]);

        Assert.NotEqual(hasher.Hash(def, verA), hasher.Hash(def, verB));
    }

    [Fact]
    public void Hash_IsStable_AcrossVersionId()
    {
        // The version Id is generated random per pass; including it in the hash would
        // defeat idempotency. This test pins that exclusion.
        var hasher = new DefaultActivityDefinitionHasher();
        var (def, _) = MakeFixture();

        var verA = NewVersion(def, id: "id-A");
        var verB = NewVersion(def, id: "id-B");

        Assert.Equal(hasher.Hash(def, verA), hasher.Hash(def, verB));
    }

    [Fact]
    public void PaletteHints_DoNotChangeExecutableActivityIdentity()
    {
        var hasher = new DefaultActivityDefinitionHasher();
        var (definition, _) = MakeFixture();
        var hinted = NewVersion(definition, designFacets: [Facet("elsa.activity-palette", """{ "containerModes": ["bpmn"] }""")]);
        Assert.Equal(hasher.Hash(definition, NewVersion(definition)), hasher.Hash(definition, hinted));
    }

    [Fact]
    public void Hash_IsStable_WhenOnlyTheActivityIconFacetChanges()
    {
        var hasher = new DefaultActivityDefinitionHasher();
        var (def, _) = MakeFixture();

        var withoutIcon = NewVersion(def, designFacets: [Facet("elsa.test.shape", """{ "value": "A" }""")]);
        var withIcon = NewVersion(def, designFacets:
        [
            Facet("elsa.test.shape", """{ "value": "A" }"""),
            new ActivityDesignFacet(
                ActivityIconName.FacetKind,
                ActivityIconName.FacetSchemaVersion,
                JsonSerializer.SerializeToElement(new { iconName = "Rocket" }))
        ]);
        var changedIcon = NewVersion(def, designFacets:
        [
            Facet("elsa.test.shape", """{ "value": "A" }"""),
            new ActivityDesignFacet(
                ActivityIconName.FacetKind,
                ActivityIconName.FacetSchemaVersion,
                JsonSerializer.SerializeToElement(new { iconName = "Mail" }))
        ]);

        Assert.Equal(hasher.Hash(def, withoutIcon), hasher.Hash(def, withIcon));
        Assert.Equal(hasher.Hash(def, withIcon), hasher.Hash(def, changedIcon));
    }

    [Fact]
    public void Hash_Changes_WhenTheInputTierChanges()
    {
        var hasher = new DefaultActivityDefinitionHasher();
        var (def, _) = MakeFixture();
        var unset = Input("url");
        var essential = unset with { Tier = ActivityInputTiers.Essential };
        var optional = unset with { Tier = ActivityInputTiers.Optional };

        var withoutTier = NewVersion(def, inputs: [unset]);
        var withTier = NewVersion(def, inputs: [essential]);
        var changedTier = NewVersion(def, inputs: [optional]);

        Assert.NotEqual(hasher.Hash(def, withoutTier), hasher.Hash(def, withTier));
        Assert.NotEqual(hasher.Hash(def, withTier), hasher.Hash(def, changedTier));
    }

    [Fact]
    public void Hash_IsStable_AcrossVersionDifferences()
    {
        // Version is row identity, not projected content. The reconciler uses it to find the row;
        // the hash then answers whether the same row identity points at different content.
        var hasher = new DefaultActivityDefinitionHasher();
        var (def, _) = MakeFixture();

        var verA = NewVersion(def, version: "1.0.0+oldbuild");
        var verB = NewVersion(def, version: "1.0.1+newbuild");

        Assert.Equal(hasher.Hash(def, verA), hasher.Hash(def, verB));
    }

    private static (IActivityDefinition def, IActivityDefinitionVersion ver) MakeFixture(
        string displayName = "Display")
    {
        var def = new FakeDefinition(
            Id: "def-id",
            ActivityTypeKey: "Acme.Foo",
            SourceKind: "Json",
            SourceId: "Acme.Pkg",
            Category: "Test",
            DisplayName: displayName,
            Description: null);

        return (def, NewVersion(def));
    }

    private static IActivityDefinitionVersion NewVersion(
        IActivityDefinition def,
        string id = "ver-id",
        string version = "1.0.0",
        string sourceKind = "Json",
        string sourceId = "Acme.Pkg",
        IEnumerable<ActivityDesignFacet>? designFacets = null,
        IEnumerable<InputDefinition>? inputs = null) =>
        new FakeVersion(
            Id: id,
            Version: version,
            DefinitionId: def.Id,
            ActivityTypeKey: def.ActivityTypeKey,
            ProviderKey: "elsa.clr-activity",
            ProviderSchemaVersion: "1",
            ConsumerKey: WellKnownRuntimeActivityConsumers.ClrActivity,
            ConsumerSchemaVersion: "1",
            DescriptorPayload: JsonSerializer.SerializeToElement(new ClrActivityDescriptor("Acme.Pkg.Foo")),
            SourceKind: sourceKind,
            SourceId: sourceId,
            ExecutionType: ActivityExecutionType.Action,
            Inputs: inputs ?? [],
            Outputs: [],
            DesignFacets: designFacets ?? [],
            Definition: def);

    private static InputDefinition Input(string referenceKey) =>
        new(referenceKey, referenceKey, new TypeReference("String"), null, referenceKey, null, IsNullable: true);

    private static ActivityDesignFacet Facet(string kind, string json)
    {
        using var document = JsonDocument.Parse(json);
        return new ActivityDesignFacet(kind, "1.0.0", document.RootElement);
    }

    private sealed record FakeDefinition(
        string Id, string ActivityTypeKey, string SourceKind, string SourceId,
        string Category, string? DisplayName, string? Description
    ) : IActivityDefinition;

    private sealed record FakeVersion(
        string Id, string Version, string DefinitionId, string ActivityTypeKey,
        string ProviderKey, string ProviderSchemaVersion, string ConsumerKey, string ConsumerSchemaVersion,
        JsonElement DescriptorPayload, string SourceKind, string SourceId,
        ActivityExecutionType ExecutionType, IEnumerable<InputDefinition> Inputs, IEnumerable<OutputDefinition> Outputs,
        IEnumerable<ActivityDesignFacet> DesignFacets, IActivityDefinition Definition,
        string Hash = ""
    ) : IActivityDefinitionVersion;
}
