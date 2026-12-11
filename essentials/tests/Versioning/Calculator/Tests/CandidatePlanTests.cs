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
