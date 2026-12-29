using Elsa.Versioning.Calculator;

namespace Elsa.Versioning.Publisher;

/// <summary>
/// Records a promoted release candidate's versions on <c>publish-state</c> (spec 150 GA-005), so main's next previews
/// follow them. The promotion pushes the packages; this never reaches a feed.
/// </summary>
public static class RecordReleaseCommand
{
    /// <param name="repository">A directory inside the repository, with the candidate's commit.</param>
    /// <param name="planDirectory">The candidate run's plan output.</param>
    /// <param name="checkOnly">True to only verify that the candidate can be recorded, before anything is pushed.</param>
    /// <exception cref="PublishRefusedException">The plan is no candidate, or the candidate is stale: something was published after it was planned.</exception>
    public static void Run(string repository, string planDirectory, bool checkOnly, IPublishState state, TextWriter log)
    {
        var plan = PublishPlan.Load(Path.Join(planDirectory, PlanFiles.Plan));
        if (plan.Mode != PublishMode.Candidate)
            throw new PublishRefusedException($"The plan is a {plan.Mode.Name()} run, not a release candidate.");

        var tip = state.FetchTip();
        var record = PlanCommand.RecordFor(plan, state);
        var computation = PlanCommand.Compute(new GitRepository(repository), plan, record);
        if (computation.ToJson() != File.ReadAllText(Path.Join(planDirectory, PlanFiles.Computation)))
            throw new InvalidOperationException($"Recomputing the candidate at {plan.Commit} gives other versions than its {PlanFiles.Computation}.");

        var released = PackagePublisher.Updated(
            record, computation.Packages.Select(package => new PublishedPackage(package.PackageId, package.Version, plan.Commit, package.Version)), plan.Commit);
        if (tip != plan.StateCommit)
        {
            // A promotion that stopped after this step runs it again.
            if (tip is null || state.Read(tip).Serialize() != released.Serialize())
                throw new PublishRefusedException(
                    $"{GitPublishState.DefaultBranch} moved from {plan.StateCommit} to {tip ?? "nothing"} since the candidate was planned, so its versions are stale. Build a new candidate.");

            log.WriteLine($"The release is already recorded as {tip}.");
            return;
        }

        if (checkOnly)
            log.WriteLine($"The candidate's {computation.Packages.Count} package(s) can be recorded on {tip}.");
        else
            log.WriteLine($"Recorded {computation.Packages.Count} package(s) as {state.Write(released, tip, $"Record the release of {plan.Commit}")}.");
    }
}
