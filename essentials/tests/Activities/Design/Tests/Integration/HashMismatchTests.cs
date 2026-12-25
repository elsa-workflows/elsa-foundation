using Elsa.Activities.Design.Reconciliation.Exceptions;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Primitives.Enums;
using Elsa.Primitives.Models;
using Xunit;

namespace Elsa.Activities.Design.Tests.Integration;

/// <summary>
/// The Model X duplicate path: when a second pass contributes the same
/// <c>(DefinitionId, Version)</c> as an already-persisted row, the reconciler compares the
/// incoming content hash to the persisted one.
/// - Different content (here, a changed <c>Description</c>) → <see cref="ActivityVersionHashMismatchException"/>,
///   surfacing the broken source loudly and persisting nothing new.
/// - A hash difference that is only input <c>Tier</c> → refresh the stored inputs and hash in place.
/// - Identical content → a genuine duplicate, handled per the <see cref="DuplicateHandling"/> option:
///   skipped silently by default, or thrown when configured to throw.
/// </summary>
public sealed class HashMismatchTests
{
    [Fact]
    public async Task SameVersionDifferentContent_ThrowsHashMismatch_AndAppendsNothing()
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model("first"))).Reconcile(CancellationToken.None);
        Assert.Single(store.Versions);

        var ex = await Assert.ThrowsAsync<ActivityVersionHashMismatchException>(
            () => InMemoryReconcilerHarness.BuildReconciler(store, Source(Model("second"))).Reconcile(CancellationToken.None));

        Assert.Equal("1.0.0", ex.PersistedVersion);
        Assert.Equal("1.0.0", ex.IncomingVersion);
        Assert.Single(store.Versions);
    }

    [Fact]
    public async Task SameCoreVersionDifferentBuildMetadataDifferentContent_ThrowsWithBothVersionsSurfaced()
    {
        // The real-world case (the DesignFacets scenario): a persisted row built from one commit
        // (build metadata 'oldbuild') and an incoming candidate built from another ('newbuild') share
        // SemVer core 1.0.0 — so they are the same logical version — but their version-level content
        // differs. The exception must surface each side's full version string so the operator can tell
        // the two builds apart (the message previously showed the incoming metadata on both sides).
        var store = new InMemoryReconcilerHarness.CatalogStore();

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model(version: "1.0.0+oldbuild", descriptorAlias: "Object"))).Reconcile(CancellationToken.None);

        var ex = await Assert.ThrowsAsync<ActivityVersionHashMismatchException>(
            () => InMemoryReconcilerHarness.BuildReconciler(store, Source(Model(version: "1.0.0+newbuild", descriptorAlias: "String"))).Reconcile(CancellationToken.None));

        Assert.Equal("1.0.0+oldbuild", ex.PersistedVersion);
        Assert.Equal("1.0.0+newbuild", ex.IncomingVersion);
        Assert.Single(store.Versions);
    }

    [Fact]
    public async Task SameVersionSameContent_SkippedByDefault()
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model("same"))).Reconcile(CancellationToken.None);
        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model("same"))).Reconcile(CancellationToken.None);

        Assert.Single(store.Versions);
    }

    [Fact]
    public async Task SameVersionSameContentWithDifferentBuildMetadata_SkippedByDefault()
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model("same", "1.0.0+oldbuild"))).Reconcile(CancellationToken.None);
        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model("same", "1.0.0+newbuild"))).Reconcile(CancellationToken.None);

        Assert.Single(store.Versions);
    }

    [Fact]
    public async Task SameVersionDifferentInputNullability_ThrowsHashMismatch()
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();

        await InMemoryReconcilerHarness.BuildReconciler(
            store,
            Source(Model(inputs: [Input(isNullable: false)]))).Reconcile(CancellationToken.None);

        await Assert.ThrowsAsync<ActivityVersionHashMismatchException>(
            () => InMemoryReconcilerHarness.BuildReconciler(
                store,
                Source(Model(inputs: [Input(isNullable: true)]))).Reconcile(CancellationToken.None));

        var persisted = Assert.Single(store.Versions);
        Assert.False(Assert.Single(persisted.Inputs).IsNullable);
    }

    [Fact]
    public async Task SameCoreVersionDifferentBuildMetadataDefinitionLevelChange_ThrowsHashMismatch()
    {
        // Regression (issue #537): a definition-level content change (here Description) that arrives
        // under differing build metadata (1.0.0+oldbuild vs 1.0.0+newbuild) must NOT be misclassified
        // as a build-metadata-only duplicate. The build-metadata check has to hash the INCOMING
        // definition's content, so a genuine definition-level edit falls through to the hash-mismatch
        // throw rather than being silently skipped.
        var store = new InMemoryReconcilerHarness.CatalogStore();

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model("first", "1.0.0+oldbuild"))).Reconcile(CancellationToken.None);
        Assert.Single(store.Versions);

        var ex = await Assert.ThrowsAsync<ActivityVersionHashMismatchException>(
            () => InMemoryReconcilerHarness.BuildReconciler(store, Source(Model("second", "1.0.0+newbuild"))).Reconcile(CancellationToken.None));

        Assert.Equal("1.0.0+oldbuild", ex.PersistedVersion);
        Assert.Equal("1.0.0+newbuild", ex.IncomingVersion);
        Assert.Single(store.Versions);
    }

    [Fact]
    public async Task SameVersionSameContent_ThrowsWhenDuplicateHandlingIsThrow()
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model("same"))).Reconcile(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => InMemoryReconcilerHarness.BuildReconciler(store, Source(Model("same")), DuplicateHandling.Throw).Reconcile(CancellationToken.None));

        Assert.Single(store.Versions);
    }

    [Fact]
    public async Task SameVersionAddingOrChangingTheActivityIconFacet_DoesNotThrowHashMismatch()
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model())).Reconcile(CancellationToken.None);
        Assert.Single(store.Versions);

        await InMemoryReconcilerHarness.BuildReconciler(
            store,
            Source(Model(designFacets: [ActivityIconName.ToFacet("Rocket")!]))).Reconcile(CancellationToken.None);

        await InMemoryReconcilerHarness.BuildReconciler(
            store,
            Source(Model(designFacets: [ActivityIconName.ToFacet("Mail")!]))).Reconcile(CancellationToken.None);

        Assert.Single(store.Versions);
    }

    [Fact]
    public async Task SameVersionChangingTheInputTier_UpdatesTheStoredTier()
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();
        var unset = Input(isNullable: false);

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model(inputs: [unset]))).Reconcile(CancellationToken.None);
        var first = Assert.Single(store.Versions);
        var originalHash = first.Hash;
        Assert.Null(Assert.Single(first.Inputs).Tier);

        await InMemoryReconcilerHarness.BuildReconciler(
            store,
            Source(Model(inputs: [unset with { Tier = ActivityInputTiers.Optional }]))).Reconcile(CancellationToken.None);

        var persisted = Assert.Single(store.Versions);
        Assert.Equal(ActivityInputTiers.Optional, Assert.Single(persisted.Inputs).Tier);
        Assert.NotEqual(originalHash, persisted.Hash);
    }

    [Fact]
    public async Task SameVersionChangingTheInputTierAndDescription_ThrowsHashMismatch()
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();
        var unset = Input(isNullable: false);

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model(inputs: [unset]))).Reconcile(CancellationToken.None);

        await Assert.ThrowsAsync<ActivityVersionHashMismatchException>(
            () => InMemoryReconcilerHarness.BuildReconciler(
                store,
                Source(Model("changed", inputs: [unset with { Tier = ActivityInputTiers.Optional }]))).Reconcile(CancellationToken.None));

        var persisted = Assert.Single(store.Versions);
        Assert.Null(Assert.Single(persisted.Inputs).Tier);
    }

    [Fact]
    public async Task SameVersionUnchangedInputTier_IsANoOp()
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();
        var optional = Input(isNullable: false) with { Tier = ActivityInputTiers.Optional };

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model(inputs: [optional]))).Reconcile(CancellationToken.None);
        var first = Assert.Single(store.Versions);
        var hash = first.Hash;
        Assert.Equal(ActivityInputTiers.Optional, Assert.Single(first.Inputs).Tier);

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model(inputs: [optional]))).Reconcile(CancellationToken.None);

        var persisted = Assert.Single(store.Versions);
        Assert.Equal(hash, persisted.Hash);
        Assert.Equal(ActivityInputTiers.Optional, Assert.Single(persisted.Inputs).Tier);
    }

    [Fact]
    public async Task SameVersionSameContent_ThrowsWhenDuplicateHandlingIsUnknown()
    {
        // An out-of-range DuplicateHandling value (a future member, or an unchecked cast) must not
        // silently no-op the hash-matched duplicate path — a genuine duplicate would otherwise vanish
        // with neither throw nor skip-log. Fail-fast instead (issue #417 item 4b).
        var store = new InMemoryReconcilerHarness.CatalogStore();

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Model("same"))).Reconcile(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => InMemoryReconcilerHarness.BuildReconciler(store, Source(Model("same")), (DuplicateHandling)999).Reconcile(CancellationToken.None));

        Assert.Single(store.Versions);
    }

    /// <summary>A graph from a file holds the installed activity versions, and stays the same content after a host upgrade.</summary>
    [Fact]
    public async Task AGraphGetsTheInstalledActivityVersions_AndAHostUpgradeIsNoChange()
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();
        var graph = Model() with { Descriptor = new { root = new { activityVersionId = "Elsa.WriteLine@4.0.0" } } };

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(graph), activityRegistry: InstalledActivities.Registry(("Elsa.WriteLine", "4.0.1"))).Reconcile(CancellationToken.None);
        await InMemoryReconcilerHarness.BuildReconciler(store, Source(graph), activityRegistry: InstalledActivities.Registry(("Elsa.WriteLine", "4.1.0"))).Reconcile(CancellationToken.None);

        Assert.Equal("Elsa.WriteLine@4.0.1", Assert.Single(store.Versions).DescriptorPayload.GetProperty("root").GetProperty("activityVersionId").GetString());
    }

    /// <summary>After a host upgrade, a graph still accepts what an unchanged version may change: its input tier and its build metadata.</summary>
    [Fact]
    public async Task AGraphStoredByAnEarlierHost_StillAcceptsATierAndABuildMetadataChange()
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();
        var input = Input(isNullable: false);
        var graph = Model(inputs: [input]) with { Descriptor = new { root = new { activityVersionId = "Elsa.WriteLine@4.0.0" } } };
        var upgraded = InstalledActivities.Registry(("Elsa.WriteLine", "4.1.0"));
        await InMemoryReconcilerHarness.BuildReconciler(store, Source(graph), activityRegistry: InstalledActivities.Registry(("Elsa.WriteLine", "4.0.1"))).Reconcile(CancellationToken.None);

        await InMemoryReconcilerHarness.BuildReconciler(store, Source(graph with { Version = $"{graph.Version}+build.2" }), activityRegistry: upgraded).Reconcile(CancellationToken.None);
        await InMemoryReconcilerHarness.BuildReconciler(store, Source(graph with { Inputs = [input with { Tier = ActivityInputTiers.Optional }] }), activityRegistry: upgraded).Reconcile(CancellationToken.None);

        Assert.Equal(ActivityInputTiers.Optional, Assert.Single(Assert.Single(store.Versions).Inputs).Tier);
    }

    /// <summary>The refresh keeps the stored activity versions, so it can't be how a graph comes to require a later one.</summary>
    [Fact]
    public async Task AGraphStoredByAnEarlierHost_RefusesALaterActivityVersion()
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();
        await InMemoryReconcilerHarness.BuildReconciler(store, Source(Graph("4.0.1")), activityRegistry: InstalledActivities.Registry(("Elsa.WriteLine", "4.0.1"))).Reconcile(CancellationToken.None);

        await Assert.ThrowsAsync<ActivityVersionHashMismatchException>(() =>
            InMemoryReconcilerHarness.BuildReconciler(store, Source(Graph("4.0.2")), activityRegistry: InstalledActivities.Registry(("Elsa.WriteLine", "4.1.0"))).Reconcile(CancellationToken.None));

        static ActivityVersionReconciliationModel Graph(string writeLine) =>
            Model(inputs: []) with { Descriptor = new { root = new { activityVersionId = $"Elsa.WriteLine@{writeLine}" } } };
    }

    /// <summary>The runtime stores a version id in a 128-character column, so a longer one is refused before anything is stored.</summary>
    [Theory]
    [InlineData(122, true)]
    [InlineData(123, false)]
    public async Task AVersionIdThatNoRuntimeColumnHolds_IsRefusedByName(int keyLength, bool accepted)
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();
        var model = Model() with { ActivityTypeKey = new string('a', keyLength), Version = "1.0.0" };
        var reconcile = InMemoryReconcilerHarness.BuildReconciler(store, Source(model)).Reconcile(CancellationToken.None);

        if (accepted)
            await reconcile;
        else
            Assert.Contains($"{model.ActivityTypeKey}@1.0.0", (await Assert.ThrowsAsync<InvalidActivityVersionReconciliationEntryException>(() => reconcile)).Message);

        Assert.Equal(accepted ? 1 : 0, store.Versions.Count);
    }

    private static IActivityReconciliationSource Source(ActivityVersionReconciliationModel model) =>
        new InMemoryReconcilerHarness.InMemorySource("stub", "CLR", model);

    // Single factory for both cases: vary `description` for a definition-level content difference,
    // or `descriptorAlias` (carried into DescriptorPayload) for a version-level one.
    private static ActivityVersionReconciliationModel Model(
        string description = "same",
        string version = "1.0.0",
        string descriptorAlias = "Object",
        IReadOnlyCollection<InputDefinition>? inputs = null,
        IReadOnlyCollection<ActivityDesignFacet>? designFacets = null) =>
        new(
            Id: null,
            Version: version,
            ActivityTypeKey: "Acme.Activities.Greet",
            DisplayName: null,
            Category: "Acme",
            Description: description,
            ProviderKey: "elsa.clr-activity",
            ProviderSchemaVersion: "1",
            ConsumerKey: "elsa.clr-activity",
            ConsumerSchemaVersion: "1",
            Descriptor: new ClrActivityDescriptor(descriptorAlias),
            Inputs: inputs ?? [],
            Outputs: [],
            DesignFacets: designFacets ?? []);

    private static InputDefinition Input(bool isNullable) =>
        new(
            "message",
            "Message",
            new TypeReference("String"),
            StorageDriverType: null,
            DisplayName: "Message",
            Category: null,
            IsNullable: isNullable);
}
