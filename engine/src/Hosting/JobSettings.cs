using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>What a host changes about one background job. An unset value leaves what the job's module declares.</summary>
public sealed class JobSettings
{
    /// <summary>How often the job runs at most when it reports a failure that is safe to retry. One turns its retries off.</summary>
    public int? MaxAttempts { get; set; }

    /// <summary>The wait before the second attempt. It doubles with every further attempt.</summary>
    public TimeSpan? FirstDelay { get; set; }

    /// <summary>
    /// The worker pool that runs the job. Unset is the pool of the workflow's workload class, or else the default pool. Every host needs the
    /// same value.
    /// </summary>
    public string? Pool { get; set; }
}

/// <param name="PerHost">How many jobs run at once in this host.</param>
/// <param name="PerWorkflow">How many jobs of one workflow run at once, over all hosts.</param>
/// <param name="MaxAttempts">The upper limit for the attempts of every job, or null for none.</param>
/// <param name="MaxLostAttempts">How many attempts of a job may be lost before it fails.</param>
/// <param name="ByName">The settings of single jobs.</param>
/// <param name="Pools">The worker pools that this host is in, in lower case.</param>
/// <param name="ByWorkloadClass">The worker pools of the workload classes that have one, by the number of the class, in lower case.</param>
internal sealed record EngineJobSettings(int PerHost, int PerWorkflow, int? MaxAttempts, int MaxLostAttempts, IReadOnlyDictionary<string, JobSettings> ByName,
    IReadOnlyList<string> Pools, IReadOnlyDictionary<int, string> ByWorkloadClass)
{
    /// <summary>The pools that get jobs from this host's workflows, and that it is not in.</summary>
    internal IReadOnlyList<string> OtherPools => [.. ByName.Keys.Select(PoolOf).OfType<string>().Concat(ByWorkloadClass.Values)
        .Append(JobPool.Default).Distinct().Except(Pools)];

    /// <summary>The worker pool that the host gives the jobs of a name, or null.</summary>
    internal string? PoolOf(string job) => ByName.GetValueOrDefault(job)?.Pool?.ToLowerInvariant();
}
