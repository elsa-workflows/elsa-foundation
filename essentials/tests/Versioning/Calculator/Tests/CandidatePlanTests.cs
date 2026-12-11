using System.Security.Cryptography;
using System.Text;
using Elsa.Maps.Projects;
using Elsa.Versioning.Calculator.Tests.Support;

namespace Elsa.Versioning.Calculator.Tests;

public sealed class CandidatePlanTests : SyntheticHistory
{
    private static readonly string[] ApprovedIds = ["Elsa.Tasks.Schedules", "Elsa.Http", "Elsa.Primitives", "Elsa.Tasks"];
    private static readonly string[] SelectedIds = ["Elsa.Tasks.Schedules", "Elsa.Primitives", "Elsa.Tasks"];
    private readonly CandidatePlanPin pin;

    public CandidatePlanTests()
    {
        var stateRevision = Repo.WriteBack(Record);
        Repo.MoveDirectory("src", "essentials/src");
        Repo.MoveDirectory("tests", "essentials/tests");
        Repo.WriteLockFiles = true;
        Repo.RegenerateMap = false;
        Repo.Delete(DependencyMapDataset.RelativePath);
        var source = Repo.Commit("Use a generated map from the consolidated tree");
        pin = new CandidatePlanPin(source, stateRevision, MapSha256(DerivedMap(source)));
    }

    [Fact]
    public void The_plan_carries_only_the_selected_package_identities_in_deterministic_order()
    {
        var before = Repo.Git("status", "--porcelain");
        var plan = Plan();
        var reordered = CandidatePlan.Validate(Repo.Calculator, pin, pin.SourceCommit, pin.PublishStateRevision,
            [.. ApprovedIds.Reverse()], ["elsa.tasks", "ELSA.PRIMITIVES", "Elsa.Tasks.Schedules"]);

        Assert.Equal(pin, plan.Pin);
        Assert.Equal(["Elsa.Http", "Elsa.Primitives", "Elsa.Tasks", "Elsa.Tasks.Schedules"], plan.ApprovedPackageIds);
        Assert.Equal(
            [new CandidatePackage("Elsa.Primitives", "essentials/src/Primitives/Elsa.Primitives.csproj", "A"),
             new CandidatePackage("Elsa.Tasks", "essentials/src/Tasks/Elsa.Tasks.csproj", "B"),
             new CandidatePackage("Elsa.Tasks.Schedules", "essentials/src/Tasks/Schedules/Elsa.Tasks.Schedules.csproj", "B")],
            plan.Packages);
        Assert.Equal(plan.ApprovedPackageIds, reordered.ApprovedPackageIds);
        Assert.Equal(plan.Packages, reordered.Packages);
        Assert.Equal(pin.SourceCommit, Repo.Head);
        Assert.Equal(pin.PublishStateRevision, Repo.Git("rev-parse", "refs/heads/publish-state"));
        Assert.Equal(before, Repo.Git("status", "--porcelain"));
    }

    [Fact]
    public void A_moved_source_is_refused_even_if_its_map_is_unchanged()
    {
        var movedSource = Repo.Commit("Advance source without changing the map");

        var error = Assert.Throws<VersionGateException>(() =>
            CandidatePlan.Validate(Repo.Calculator, pin, movedSource, pin.PublishStateRevision, ApprovedIds, SelectedIds));

        Assert.Contains("source commit", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_moved_publication_ledger_is_refused()
    {
        var movedState = Repo.WriteBack(RecordWith("Elsa.Tasks", "4.0.8-preview"));

        var error = Assert.Throws<VersionGateException>(() =>
            CandidatePlan.Validate(Repo.Calculator, pin, pin.SourceCommit, movedState, ApprovedIds, SelectedIds));

        Assert.Contains("publish-state revision", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dependency_map_from_an_earlier_source_is_refused()
    {
        Repo.AddProject("essentials/src/New/Elsa.New.csproj");
        var source = Repo.Commit("Add a new project to the map");

        var error = Assert.Throws<VersionGateException>(() => CandidatePlan.Validate(Repo.Calculator,
            pin with { SourceCommit = source }, source, pin.PublishStateRevision, ApprovedIds, SelectedIds));

        Assert.Contains("dependency map", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_committed_map_that_omits_a_new_dependency_is_refused()
    {
        var oldMap = DerivedMap(pin.SourceCommit);
        Repo.Write(DependencyMapDataset.RelativePath, oldMap);
        Repo.Project("Elsa.Http").Packages.Add("Elsa.Primitives");
        Repo.PackageVersions["Elsa.Primitives"] = "4.0.3-preview";
        var source = Repo.Commit("Add a first-party package reference without updating the committed map");
        Assert.Equal(Encoding.UTF8.GetBytes(oldMap), Repo.Calculator.ReadBlob($"{source}:{DependencyMapDataset.RelativePath}"));

        var error = Assert.Throws<VersionGateException>(() => CandidatePlan.Validate(Repo.Calculator,
            pin with { SourceCommit = source }, source,
            pin.PublishStateRevision, ["Elsa.Http"], ["Elsa.Http"]));

        Assert.Contains("dependency map", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_current_committed_map_has_the_same_digest_as_the_derived_map()
    {
        Repo.Write(DependencyMapDataset.RelativePath, DerivedMap(pin.SourceCommit));
        var source = Repo.Commit("Commit the canonical map without changing the graph");
        var sourcePin = pin with { SourceCommit = source };

        var plan = CandidatePlan.Validate(Repo.Calculator, sourcePin, source, pin.PublishStateRevision, ApprovedIds, SelectedIds);

        Assert.Equal(sourcePin, plan.Pin);
        Assert.Equal(Plan().Packages, plan.Packages);
    }

    [Theory]
    [InlineData("Elsa.Unknown", "unknown package")]
    [InlineData("Elsa.Events", "excluded from the approved inventory")]
    public void Unknown_or_excluded_packages_are_refused(string packageId, string reason)
    {
        var error = Assert.Throws<VersionGateException>(() => Plan([.. SelectedIds, packageId]));

        Assert.Contains(packageId, error.Message, StringComparison.Ordinal);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_first_party_dependency_cannot_be_omitted_from_the_selection()
    {
        var error = Assert.Throws<VersionGateException>(() => Plan(["Elsa.Tasks.Schedules", "Elsa.Tasks"]));

        Assert.Contains("first-party packages missing", error.Message, StringComparison.Ordinal);
        Assert.Contains("Elsa.Primitives", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_approved_inventory_must_be_closed_even_when_selecting_an_unrelated_package()
    {
        var error = Assert.Throws<VersionGateException>(() => CandidatePlan.Validate(Repo.Calculator,
            pin, pin.SourceCommit, pin.PublishStateRevision, ["Elsa.Http", "Elsa.Tasks.Schedules"], ["Elsa.Http"]));

        Assert.Contains("missing from the approved inventory", error.Message, StringComparison.Ordinal);
        Assert.Contains("Elsa.Tasks", error.Message, StringComparison.Ordinal);
        Assert.Contains("Elsa.Primitives", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_package_reference_to_a_first_party_package_also_requires_explicit_selection(bool pinnedTransitive)
    {
        var project = Repo.Project("Elsa.Http");
        var references = pinnedTransitive ? project.PinnedTransitive : project.Packages;
        references.Add("Elsa.Primitives");
        Repo.PackageVersions["Elsa.Primitives"] = "4.0.3-preview";
        var source = Repo.Commit("Depend on a first-party package by ID");

        var error = Assert.Throws<VersionGateException>(() => CandidatePlan.Validate(Repo.Calculator,
            pin with { SourceCommit = source, DependencyMapSha256 = MapSha256(DerivedMap(source)) }, source,
            pin.PublishStateRevision, ["Elsa.Http", "Elsa.Primitives"], ["Elsa.Http"]));

        Assert.Contains("missing from the candidate selection", error.Message, StringComparison.Ordinal);
        Assert.Contains("Elsa.Primitives", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_stable_plan_advances_the_selected_preview_and_preserves_excluded_and_retired_records()
    {
        var previews = RecordSyntheticPreviews();
        var retired = new PublishedPackage("Elsa.Retired", PackageVersionNumber.Parse("4.0.99-preview", "fixture"), previews.LastPublishCommit!);
        var record = new PublishedVersions(previews.LastPublishCommit, [.. previews.Packages, retired]);
        Repo.PrereleaseLabel = string.Empty;
        var source = Repo.Commit("Clear the prerelease label in the synthetic source");
        var plan = PlanAt(source, record, ApprovedIds, ["Elsa.Http"]);

        var selected = Assert.Single(plan.ComputeStableVersions(Repo.Calculator));

        Assert.Equal("Elsa.Http", selected.Package.PackageId);
        Assert.Equal(new PackageVersionNumber(4, 0, 5, null), selected.Version);
        Assert.True(selected.RequiresBuild);
        Assert.Equal(plan.Pin.PublishStateRevision, Repo.Git("rev-parse", "refs/heads/publish-state"));
        Assert.Equal(record.Serialize(), PublishedVersions.Load(Repo.Calculator, plan.Pin.PublishStateRevision).Serialize());
    }

    [Fact]
    public void An_unpublished_independent_package_starts_at_patch_zero()
    {
        Repo.AddProject("essentials/src/New/Elsa.New.csproj");
        var source = Repo.Commit("Add a new package to the synthetic source");
        var plan = PlanAt(source, Record, ["Elsa.New"], ["Elsa.New"]);

        var first = Assert.Single(plan.ComputeStableVersions(Repo.Calculator));

        Assert.Equal("Elsa.New", first.Package.PackageId);
        Assert.Equal(new PackageVersionNumber(4, 0, 0, null), first.Version);
        Assert.True(first.RequiresBuild);
    }

    [Fact]
    public void The_synthetic_group_advances_past_each_members_previous_record()
    {
        var group = new[] { "Elsa.Events.Core", "Elsa.Primitives" };
        var previews = RecordSyntheticPreviews();
        var record = new PublishedVersions(previews.LastPublishCommit, previews.Packages.Select(package => package.PackageId == "Elsa.Events.Core"
            ? package with { Version = PackageVersionNumber.Parse("4.0.9-preview", "fixture") }
            : package));
        Repo.PrereleaseLabel = string.Empty;
        var source = Repo.Commit("Clear the prerelease label for the synthetic group");
        var plan = PlanAt(source, record, group, group);

        var versions = plan.ComputeStableVersions(Repo.Calculator);

        Assert.Equal(group, versions.Select(package => package.Package.PackageId));
        Assert.All(versions, package =>
        {
            Assert.Equal(new PackageVersionNumber(4, 0, 10, null), package.Version);
            Assert.True(package.Version.CompareNumeric(record.Find(package.Package.PackageId)!.Version) > 0);
            Assert.True(package.RequiresBuild);
        });
    }

    [Fact]
    public void A_partial_stable_group_reuses_the_recorded_member_and_completes_the_other_at_its_version()
    {
        var group = new[] { "Elsa.Events.Core", "Elsa.Primitives" };
        var previews = RecordSyntheticPreviews();
        Repo.PrereleaseLabel = string.Empty;
        var source = Repo.Commit("Clear the prerelease label in the synthetic source");
        var stable = new PackageVersionNumber(4, 0, 4, null);
        var partial = new PublishedVersions(source, previews.Packages.Select(package => package.PackageId == "Elsa.Primitives"
            ? package with { Version = stable, Commit = source }
            : package));
        var plan = PlanAt(source, partial, group, group);

        var versions = plan.ComputeStableVersions(Repo.Calculator);

        Assert.Collection(versions,
            missing =>
            {
                Assert.Equal("Elsa.Events.Core", missing.Package.PackageId);
                Assert.Equal(stable, missing.Version);
                Assert.True(missing.RequiresBuild);
            },
            settled =>
            {
                Assert.Equal("Elsa.Primitives", settled.Package.PackageId);
                Assert.Equal(stable, settled.Version);
                Assert.False(settled.RequiresBuild);
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dependency_closed_selection_cannot_omit_a_member_of_an_advancing_group(bool selectedMemberAlreadySettled)
    {
        var previews = RecordSyntheticPreviews();
        Repo.PrereleaseLabel = string.Empty;
        var source = Repo.Commit("Clear the prerelease label for the synthetic group");
        var record = selectedMemberAlreadySettled
            ? new PublishedVersions(source, previews.Packages.Select(package => package.PackageId == "Elsa.Primitives"
                ? package with { Version = new PackageVersionNumber(4, 0, 4, null), Commit = source }
                : package))
            : previews;
        var plan = PlanAt(source, record, ["Elsa.Events.Core", "Elsa.Primitives"], ["Elsa.Primitives"]);

        var error = Assert.Throws<VersionGateException>(() => plan.ComputeStableVersions(Repo.Calculator));

        Assert.Contains("advancing Line A", error.Message, StringComparison.Ordinal);
        Assert.Contains("Elsa.Events.Core", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_advancing_group_accepts_a_members_custom_package_id()
    {
        var previews = RecordSyntheticPreviews();
        Repo.Project("Elsa.Events.Core").PackageId = "Elsa.Contracts.Events";
        Repo.PrereleaseLabel = string.Empty;
        var source = Repo.Commit("Use a custom package id for a Line A project");
        var group = new[] { "Elsa.Contracts.Events", "Elsa.Primitives" };
        var plan = PlanAt(source, previews, group, group);

        var versions = plan.ComputeStableVersions(Repo.Calculator);

        Assert.Equal(group, versions.Select(package => package.Package.PackageId));
        Assert.All(versions, package => Assert.True(package.RequiresBuild));
    }

    [Fact]
    public void A_line_b_package_id_matching_a_project_name_cannot_complete_line_a()
    {
        var previews = RecordSyntheticPreviews();
        Repo.Project("Elsa.Events.Core").PackageId = "Elsa.Contracts.Events";
        Repo.Project("Elsa.Http").PackageId = "Elsa.Events.Core";
        Repo.PrereleaseLabel = string.Empty;
        var source = Repo.Commit("Use a Line A project name as a Line B package id");
        var plan = PlanAt(source, previews, ["Elsa.Contracts.Events", "Elsa.Events.Core", "Elsa.Primitives"], ["Elsa.Events.Core", "Elsa.Primitives"]);

        var error = Assert.Throws<VersionGateException>(() => plan.ComputeStableVersions(Repo.Calculator));

        Assert.Contains("advancing Line A: Elsa.Contracts.Events", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_preview_without_numeric_advancement_cannot_become_a_stable_result()
    {
        var previews = RecordSyntheticPreviews();
        var plan = PlanAt(previews.LastPublishCommit!, previews, ["Elsa.Http"], ["Elsa.Http"]);

        var error = Assert.Throws<VersionGateException>(() => plan.ComputeStableVersions(Repo.Calculator));

        Assert.Contains("Elsa.Http", error.Message, StringComparison.Ordinal);
        Assert.Contains("no numeric advancement from 4.0.4-preview", error.Message, StringComparison.Ordinal);
    }

    private PublishedVersions RecordSyntheticPreviews()
    {
        Repo.PrereleaseLabel = "preview";
        var source = Repo.Commit("Record the synthetic preview source");
        return new PublishedVersions(source, Record.Packages.Select(package => package with { Commit = source }));
    }

    private CandidatePlan PlanAt(string source, PublishedVersions record, string[] approved, string[] selected)
    {
        var revision = Repo.WriteBack(record);
        var sourcePin = new CandidatePlanPin(source, revision, MapSha256(DerivedMap(source)));
        return CandidatePlan.Validate(Repo.Calculator, sourcePin, source, revision, approved, selected);
    }

    private string DerivedMap(string source)
    {
        using var objects = new ObjectCache(Repo.Calculator);
        var tree = Repo.Calculator.ListTree(source).ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        return DependencyMapJson.Serialize(new CommitTree(objects, source, tree));
    }

    private static string MapSha256(string map) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(map)));

    private CandidatePlan Plan(IReadOnlyList<string>? selected = null) =>
        CandidatePlan.Validate(Repo.Calculator, pin, pin.SourceCommit, pin.PublishStateRevision, ApprovedIds, selected ?? SelectedIds);
}
