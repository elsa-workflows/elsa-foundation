using System.Text.RegularExpressions;
using System.Xml.Linq;
using Elsa.Versioning.Calculator;
using Elsa.Versioning.Calculator.Tests.Support;
using Elsa.Versioning.Publisher.Tests.Support;

namespace Elsa.Versioning.Publisher.Tests;

/// <summary>
/// A release candidate (spec 150 GA-001, GA-002): the listed packages and what they reference, at final versions, built
/// from a release branch and never pushed.
/// </summary>
public sealed class ReleaseCandidateTests : PublishingHistory
{
    private const string ReleaseBranch = "refs/heads/release/4.0";

    /// <summary>
    /// <c>Elsa.Tasks</c> brings <c>Elsa.Primitives</c>, and that brings the rest of Line A. <c>Elsa.Http</c> changed too, but
    /// nothing listed references it, so it stays a preview.
    /// </summary>
    [Fact]
    public async Task A_candidate_holds_the_listed_packages_and_their_references_at_final_versions()
    {
        await BootstrapAsync();
        Edit("src/Http/Http.cs");
        CommitReleaseList("Elsa.Tasks # why it ships");

        var run = PlanAndPack(reference: ReleaseBranch, candidate: true);

        Assert.Equal((PublishMode.Candidate, OriginStateTip), (run.Plan.Mode, run.Plan.StateCommit));
        Assert.Equal(["Elsa.Events.Core.4.0.1.nupkg", "Elsa.Primitives.4.0.1.nupkg", "Elsa.Tasks.4.0.1.nupkg"],
            Directory.EnumerateFiles(Path.Join(run.Directory, PlanFiles.Packages)).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        var properties = File.ReadAllText(Path.Join(run.Directory, PlanFiles.PackProperties));
        Assert.Contains("<ElsaComputedPackageVersion>4.0.1</ElsaComputedPackageVersion>", properties, StringComparison.Ordinal);
        Assert.DoesNotContain("Elsa.Http", properties, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_candidate_is_never_pushed()
    {
        await BootstrapAsync();
        CommitReleaseList("Elsa.Tasks");
        var (pushes, state) = (Feed.Pushes.Count, OriginStateTip);

        var run = PlanAndPack(reference: ReleaseBranch, candidate: true);

        await Assert.ThrowsAsync<PublishRefusedException>(() => PublishAsync(run));
        Assert.Equal((pushes, state), (Feed.Pushes.Count, OriginStateTip));
    }

    [Theory]
    [InlineData(PublishPlan.MainRef, false, true)]
    [InlineData(ReleaseBranch, true, true)]
    [InlineData(ReleaseBranch, false, false)]
    public void A_candidate_from_main_as_a_bootstrap_or_before_the_record_is_refused(string reference, bool bootstrap, bool stateExists) =>
        Assert.Throws<PublishRefusedException>(() => PublishPlan.Decide(reference, bootstrap, candidate: true, stateExists));

    [Fact]
    public async Task A_listed_package_the_commit_does_not_have_is_refused()
    {
        await BootstrapAsync();
        CommitReleaseList("Elsa.Retired");

        var refused = Assert.Throws<InvalidOperationException>(() => PlanAndPack(reference: ReleaseBranch, candidate: true));
        Assert.Contains("Elsa.Retired", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Clearing main's label must not turn the ordinary preview publish into a stable release.</summary>
    [Fact]
    public async Task An_ordinary_publish_of_stable_versions_is_refused()
    {
        await BootstrapAsync();
        Repo.PrereleaseLabel = "";
        Edit("src/Http/Http.cs");
        CommitAndPush();
        var pushes = Feed.Pushes.Count;

        await Assert.ThrowsAsync<PublishRefusedException>(() => RunAsync());
        Assert.Equal(pushes, Feed.Pushes.Count);
    }

    /// <summary>The images we ship must not end up on preview packages because a profile or the host gained a package the list lacks.</summary>
    [Fact]
    public void The_release_list_names_every_package_the_shipped_images_are_composed_from()
    {
        var root = RepositoryRoot.Path;
        var profiles = Path.Join(root, "docker", "profiles");
        var manifests = new[] { "core", "essentials", "elsa3-import" }.Select(profile => Path.Join(profiles, profile, "packages.txt"))
            .Concat(Directory.EnumerateFiles(Path.Join(profiles, "packs"), "*.txt"));
        var composed = manifests.SelectMany(File.ReadLines).Where(line => Regex.IsMatch(line, @"^Elsa3?\."))
            .Concat(XDocument.Load(Path.Join(root, "server", "apps", "Elsa.Foundation.Host", "Elsa.Foundation.Host.csproj"))
                .Descendants("ProjectReference").Select(reference => Path.GetFileNameWithoutExtension((string)reference.Attribute("Include")!)));

        var listed = ReleasePackages.Parse(File.ReadAllText(Path.Join(root, ReleasePackages.RelativePath)));

        Assert.Empty(composed.Except(listed));
    }

    private void CommitReleaseList(string list)
    {
        Repo.Write(ReleasePackages.RelativePath, list);
        CommitAndPush();
    }
}
