using Elsa.Versioning.Publisher.Tests.Support;

namespace Elsa.Versioning.Publisher.Tests;

/// <summary>Publishing a fix of an earlier preview from a <c>preview-fix/*</c> branch at that preview's commit.</summary>
public sealed class PreviewFixTests : PublishingHistory, IAsyncLifetime
{
    private const string Branch = "preview-fix/4001.1";
    private const string Reference = "refs/heads/" + Branch;

    private string preview = null!;

    /// <summary>A published preview, and a later publish from main that changed another package.</summary>
    public async Task InitializeAsync()
    {
        preview = (await BootstrapAsync()).Plan.Commit;
        Edit("src/Http/Http.cs");
        CommitAndPush();
        await RunAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task A_fix_publishes_only_what_it_changed_and_leaves_the_record_alone()
    {
        CommitFix(startAt: preview);
        var (pushes, tip) = (Feed.Pushes.Count, OriginStateTip);

        var run = await RunAsync(reference: Reference);

        Assert.True(run.Report!.Succeeded, run.Report.Failure);
        Assert.Equal(["Elsa.Tasks 4.0.1-fix.4001.1"], Feed.Taken.Skip(pushes));
        Assert.Equal(tip, OriginStateTip);
    }

    /// <summary>Main's next publish takes the same number, and its label sorts above the fix's.</summary>
    [Fact]
    public async Task Main_still_publishes_the_package_after_the_fix()
    {
        CommitFix(startAt: preview);
        await RunAsync(reference: Reference);
        Repo.Git("checkout", "--quiet", "main");
        Edit("src/Tasks/Scheduler.cs");
        CommitAndPush();

        var run = await RunAsync();

        Assert.True(run.Report!.Succeeded, run.Report.Failure);
        Assert.Equal("4.0.1-preview", RecordedVersions["Elsa.Tasks"]);
    }

    [Fact]
    public async Task A_fix_run_again_finds_its_packages_on_the_feed_and_a_changed_one_is_refused()
    {
        CommitFix(startAt: preview);
        await RunAsync(reference: Reference);

        var again = await RunAsync(reference: Reference);
        Assert.Equal(PackageOutcomeKind.AlreadyPublished, Assert.Single(again.Report!.Packages).Kind);

        Edit("src/Tasks/Scheduler.cs");
        Repo.Commit("Second fix");
        var changed = await RunAsync(reference: Reference);
        Assert.Contains("Every fix needs a branch of its own", changed.Report!.Failure, StringComparison.Ordinal);
    }

    /// <summary>Main's unpublished work must not reach the users of an earlier preview.</summary>
    [Fact]
    public void A_fix_that_starts_after_the_published_commit_is_refused()
    {
        Edit("src/Http/Http.cs");
        CommitFix(startAt: CommitAndPush());

        Assert.Throws<PublishRefusedException>(() => PlanAndPack(reference: Reference));
    }

    private void CommitFix(string startAt)
    {
        Repo.Git("checkout", "--quiet", "-b", Branch, startAt);
        Edit("src/Tasks/Scheduler.cs");
        Repo.Commit("Fix");
    }
}
