namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>What a host changes about one background job. An unset value leaves what the job's module declares.</summary>
public sealed class JobSettings
{
    /// <summary>How often the job runs at most when it reports a failure that is safe to retry. One turns its retries off.</summary>
    public int? MaxAttempts { get; set; }

    /// <summary>The wait before the second attempt. It doubles with every further attempt.</summary>
    public TimeSpan? FirstDelay { get; set; }
}

/// <param name="PerHost">How many jobs run at once in this host.</param>
/// <param name="PerWorkflow">How many jobs of one workflow run at once, over all hosts.</param>
/// <param name="MaxAttempts">The upper limit for the attempts of every job, or null for none.</param>
/// <param name="ByName">The settings of single jobs.</param>
internal sealed record KernelJobSettings(int PerHost, int PerWorkflow, int? MaxAttempts, IReadOnlyDictionary<string, JobSettings> ByName);
