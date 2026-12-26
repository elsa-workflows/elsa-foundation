using System.Text.Json;
using Elsa.Modularity.Planning.Catalog;
using Elsa.Modularity.Planning.Json;
using Elsa.Modularity.Planning.Models;
using Elsa.Modularity.Planning.Services;

namespace Elsa.Modularity.Planning.Tests;

public sealed class FoundationSelectionCatalogTests
{
    [Fact]
    public void Bundled_profile_plans_to_its_members_with_profile_provenance()
    {
        var catalog = FoundationSelectionCatalog.Load();
        var profile = Assert.Single(catalog.Profiles);
        var plan = SelectionPlanner.Plan(catalog, Authored(catalog, profile, profile.Members));

        Assert.Equal("actor-foundation", profile.Id);
        Assert.Equal(profile.Members.ToArray(), plan.SelectedFeatureIds.ToArray());
        Assert.Equal(profile.Members.Length, plan.Reasons.Length);
        Assert.All(plan.Reasons, reason =>
        {
            Assert.Equal("profile", reason.SourceKind);
            Assert.Equal(profile.Id, reason.SourceId);
            Assert.Equal(profile.Version, reason.SourceVersion);
        });
        Assert.Equal(profile.DependencyExplanations.Length, plan.DependencyEvidence.Length);
        Assert.All(plan.DependencyEvidence, edge => Assert.True(edge.TargetSelected));
        Assert.Contains(plan.Findings, finding => finding.Code == "inventory-unverified");
        Assert.Contains(plan.Findings, finding => finding.Code == "persistence-unverified");
    }

    [Fact]
    public void Bundled_catalog_contains_only_reviewed_selection_content()
    {
        var catalog = FoundationSelectionCatalog.Load();
        var json = JsonSerializer.Serialize(catalog);

        Assert.DoesNotContain("Server=", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password=", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("LocksFolderPath", json, StringComparison.Ordinal);
        Assert.DoesNotContain("signingKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("migrationAuthorization", json, StringComparison.OrdinalIgnoreCase);
        var group = Assert.Single(catalog.Groups, x => x.Id == "diagnostics-ef");
        Assert.Equal(4, group.DependencyExplanations.Length);
        Assert.All(group.DependencyExplanations, edge => Assert.Equal("required", edge.Mode));
        Assert.Contains(group.DependencyExplanations, edge =>
            edge.FeatureId == "DiagnosticsOpenTelemetryEntityFrameworkCore" &&
            edge.DependencyId == "DiagnosticsOpenTelemetry");
        Assert.Contains(group.DependencyExplanations, edge =>
            edge.FeatureId == "DiagnosticsStructuredLogsEntityFrameworkCore" &&
            edge.DependencyId == "DiagnosticsStructuredLogs");
        Assert.Equal(group.Digest, SelectionDigest.ComputeDefinitionDigest(group));
        Assert.Equal(catalog.Digest, SelectionDigest.ComputeCatalogDigest(catalog));
    }

    [Theory]
    [InlineData("1", "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("unpublished", null)]
    public void A_pin_on_another_catalog_stays_unresolved(string version, string? digest)
    {
        var catalog = FoundationSelectionCatalog.Load();
        var profile = Assert.Single(catalog.Profiles);
        var pin = new CatalogPin(catalog.Id, version, digest ?? catalog.Digest);
        var authored = Authored(catalog, profile, profile.Members)
            with { Catalog = pin, Accepted = new AcceptedSelection(pin.Digest, profile.Members, []) };

        Assert.Contains(SelectionPlanner.Plan(catalog, authored).Findings, finding => finding.Code == "catalog-pin-unresolved");
    }

    [Fact]
    public void Diagnostics_group_requires_explicit_capability_aggregation()
    {
        var catalog = FoundationSelectionCatalog.Load();
        var group = Assert.Single(catalog.Groups, definition => definition.Id == "diagnostics-ef");
        var authored = new AuthoredComposition("1", new CatalogPin(catalog.Id, catalog.Version, catalog.Digest),
            null, [new DefinitionReference("foundation", "group", group.Id, group.Version, group.Digest)],
            [], ["ApiCapabilities"],
            new AcceptedSelection(catalog.Digest, [.. group.Members.Where(id => id != "ApiCapabilities")], []),
            null, null);

        var plan = SelectionPlanner.Plan(catalog, authored);

        Assert.DoesNotContain("ApiCapabilities", plan.SelectedFeatureIds);
        foreach (var feature in new[] { "DiagnosticsOpenTelemetry", "DiagnosticsStructuredLogs" })
            Assert.Contains(plan.Findings, finding => finding.Code == "required-dependency-missing" &&
                finding.FeatureId == feature && finding.DependencyId == "ApiCapabilities");
    }

    [Fact]
    public void Published_group_keeps_an_explicitly_removed_required_base_feature_unresolved()
    {
        var catalog = FoundationSelectionCatalog.Load();
        var group = Assert.Single(catalog.Groups, x => x.Id == "diagnostics-ef");
        var authored = new AuthoredComposition(
            "1",
            new CatalogPin(catalog.Id, catalog.Version, catalog.Digest),
            null,
            [new DefinitionReference("foundation", "group", group.Id, group.Version, group.Digest)],
            [],
            ["DiagnosticsOpenTelemetry"],
            new AcceptedSelection(catalog.Digest, [.. group.Members.Where(id => id != "DiagnosticsOpenTelemetry")], []),
            null,
            null);

        var plan = SelectionPlanner.Plan(catalog, authored);

        Assert.DoesNotContain("DiagnosticsOpenTelemetry", plan.SelectedFeatureIds);
        Assert.Contains("DiagnosticsOpenTelemetryEntityFrameworkCore", plan.SelectedFeatureIds);
        Assert.Contains(plan.DependencyEvidence, edge =>
            edge.FeatureId == "DiagnosticsOpenTelemetryEntityFrameworkCore" &&
            edge.DependencyId == "DiagnosticsOpenTelemetry" &&
            edge.Mode == "required" && !edge.TargetSelected);
        Assert.Contains(plan.Findings, finding =>
            finding.Code == "required-dependency-missing" &&
            finding.FeatureId == "DiagnosticsOpenTelemetryEntityFrameworkCore" &&
            finding.DependencyId == "DiagnosticsOpenTelemetry");
    }

    [Fact]
    public void Bundled_catalog_reader_rejects_modified_same_version_content()
    {
        var catalog = FoundationSelectionCatalog.Load();
        var profile = Assert.Single(catalog.Profiles, x => x.Id == "actor-foundation");
        var changedProfile = profile with { Description = profile.Description + " changed" };
        var changedCatalog = catalog with
        {
            Profiles = [.. catalog.Profiles.Select(existing => existing.Id == profile.Id ? changedProfile : existing)]
        };
        var json = JsonSerializer.Serialize(changedCatalog, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        Assert.Equal("digest-mismatch", Assert.Throws<SelectionDocumentException>(() => SelectionJsonReader.ParseCatalog(json)).Code);
    }

    private static AuthoredComposition Authored(
        SelectionCatalog catalog,
        SelectionDefinition profile,
        System.Collections.Immutable.ImmutableArray<string> acceptedIds) =>
        new(
            "1",
            new CatalogPin(catalog.Id, catalog.Version, catalog.Digest),
            new DefinitionReference("foundation", profile.Kind, profile.Id, profile.Version, profile.Digest),
            [],
            [],
            [],
            new AcceptedSelection(catalog.Digest, acceptedIds, []),
            null,
            null);
}
