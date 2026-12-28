using System.Text.Json;
using Elsa.Versioning.Calculator;
using Elsa.Versioning.Calculator.Tests.Support;
using Elsa.Versioning.Publisher.Tests.Support;

namespace Elsa.Versioning.Publisher.Tests;

/// <summary>
/// A release candidate (spec 150 GA-001, GA-002): what the images ship and what that references, at final versions, built
/// from a release branch and never pushed.
/// </summary>
public sealed class ReleaseCandidateTests : PublishingHistory
{
    private const string ReleaseBranch = "refs/heads/release/4.0";

    private readonly SyntheticProject host;

    /// <summary>Moves the synthetic projects to today's roots, beside a Foundation host and the other files that define the images.</summary>
    public ReleaseCandidateTests()
    {
        Repo.MoveDirectory("src", "essentials/src");
        Repo.MoveDirectory("tests", "essentials/tests");
        host = Repo.AddProject(ReleasePackages.HostProjectPath, packable: false);
        WriteDefaultFeed();
        CommitReleaseList("");
    }

    /// <summary>
    /// <c>Elsa.Tasks</c> brings <c>Elsa.Primitives</c>, and that brings the rest of Line A. <c>Elsa.Http</c> changed too, but
    /// nothing listed references it, so it stays a preview.
    /// </summary>
    [Fact]
    public async Task A_candidate_holds_the_listed_packages_and_their_references_at_final_versions()
    {
        await BootstrapAsync();
        Edit("essentials/src/Http/Http.cs");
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

    [Fact]
    public async Task A_released_candidate_is_recorded_once_and_mains_next_preview_follows_it()
    {
        await BootstrapAsync();
        CommitReleaseList("Elsa.Tasks");
        var candidate = PlanAndPack(reference: ReleaseBranch, candidate: true);

        RecordRelease(candidate, checkOnly: true);
        Assert.Equal(candidate.Plan.StateCommit, OriginStateTip);

        RecordRelease(candidate);
        var recorded = OriginStateTip;
        RecordRelease(candidate);
        Assert.Equal(recorded, OriginStateTip);

        Edit("essentials/src/Tasks/Scheduler.cs");
        CommitAndPush();
        var next = await RunAsync();
        Assert.Equal(["Elsa.Tasks 4.0.2-preview"], next.Report!.Packages.Select(package => $"{package.PackageId} {package.Version}"));

        // The preview is held to the public API of the release, and so is everything after it.
        Assert.Contains("<ElsaReleasedPackageVersion>4.0.1</ElsaReleasedPackageVersion>",
            File.ReadAllText(Path.Join(next.Directory, PlanFiles.PackProperties)), StringComparison.Ordinal);
        Assert.Equal("4.0.1", State.Read(OriginStateTip!).Find("Elsa.Tasks")!.ReleasedVersion.ToString());
    }

    [Fact]
    public async Task A_candidate_is_stale_once_a_preview_is_published_after_it()
    {
        await BootstrapAsync();
        CommitReleaseList("Elsa.Tasks");
        var candidate = PlanAndPack(reference: ReleaseBranch, candidate: true);
        Edit("essentials/src/Http/Http.cs");
        CommitAndPush();
        await RunAsync();
        var state = OriginStateTip;

        Assert.Throws<PublishRefusedException>(() => RecordRelease(candidate));
        Assert.Equal(state, OriginStateTip);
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
        Edit("essentials/src/Http/Http.cs");
        CommitAndPush();
        var pushes = Feed.Pushes.Count;

        await Assert.ThrowsAsync<PublishRefusedException>(() => RunAsync());
        Assert.Equal(pushes, Feed.Pushes.Count);
    }

    [Fact]
    public async Task A_candidate_holds_what_the_images_ship()
    {
        await BootstrapAsync();
        Repo.Write($"{ReleasePackages.ProfilesDirectory}core/packages.txt", "@pack\nElsa.Http # why\nNpgsql [10.0.0]");
        host.References.Add("essentials/src/Events/Core/Elsa.Events.Core.csproj");
        WriteDefaultFeed("Jint [4.9.1]", "Elsa.Specifications.PackageManifests [0.0.1]", "Elsa.Tasks [4.0.0-preview]");
        Repo.Write(ReleasePackages.AdditionsPath, "dotnet-elsa");
        CommitAndPush();

        var git = new GitRepository(Repo.Root);
        Assert.Equal(["Elsa.Events.Core", "Elsa.Http", "dotnet-elsa"], ReleasePackages.ReadBuiltFromSource(git, Repo.Head).Order(StringComparer.Ordinal));
        Assert.Equal(["Elsa.Tasks"], ReleasePackages.ReadDefaultFeed(git, Repo.Head));
    }

    /// <summary>The default feed pins published previews, so it still names a package after the source merged or renamed it.</summary>
    [Fact]
    public async Task A_default_feed_package_the_source_no_longer_has_is_left_out()
    {
        await BootstrapAsync();
        WriteDefaultFeed("Elsa.Tasks [4.0.0-preview]", "Elsa.Retired [4.0.0-preview]");
        CommitAndPush();

        var run = PlanAndPack(reference: ReleaseBranch, candidate: true);

        Assert.Equal(["Elsa.Events.Core.4.0.1.nupkg", "Elsa.Primitives.4.0.1.nupkg", "Elsa.Tasks.4.0.1.nupkg"],
            Directory.EnumerateFiles(Path.Join(run.Directory, PlanFiles.Packages)).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Deleting or renaming a package must fail here, not when the release is cut. The Foundation host's default feed is
    /// left out: it pins published versions and only moves to new packages once those are published.
    /// </summary>
    [Fact]
    public void Every_package_the_images_are_built_from_exists_in_this_commit()
    {
        var git = new GitRepository(RepositoryRoot.Path);
        var ids = ReleasePackages.ReadBuiltFromSource(git, "HEAD");

        var candidate = VersionCalculator.ComputeCandidate(git, "HEAD", new PublishedVersions(null, []), ids, []);

        Assert.Empty(ids.Except(candidate.Packages.Select(package => package.PackageId), StringComparer.OrdinalIgnoreCase));
    }

    private void RecordRelease(WorkflowRun candidate, bool checkOnly = false) =>
        RecordReleaseCommand.Run(Repo.Root, candidate.Directory, checkOnly, State, TextWriter.Null);

    private void CommitReleaseList(string list)
    {
        Repo.Write(ReleasePackages.AdditionsPath, list);
        CommitAndPush();
    }

    private void WriteDefaultFeed(params string[] patterns) =>
        Repo.Write(ReleasePackages.HostSettingsPath,
            JsonSerializer.Serialize(new { Nuplane = new { Setup = new { Feeds = new[] { new { IncludePatterns = patterns } } } } }));
}
