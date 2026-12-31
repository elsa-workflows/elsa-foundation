using System.Collections.Concurrent;
using Elsa.Activities;
using Elsa.Workflows.Engine.Model;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>
/// The jobs that the modules of this host register. Decides whether and when a failed one runs again, from what its module declares
/// and what the host allows.
/// </summary>
internal sealed class EngineJobs(EngineJobSettings settings, IEnumerable<JobRegistration> registered, ILogger<EngineJobs> logger)
{
    private static readonly TimeSpan LongestDoubledDelay = TimeSpan.FromMinutes(5);
    private readonly Dictionary<string, JobRegistration> _registered = registered.ToDictionary(job => job.Name, StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _reportedMissing = new(StringComparer.Ordinal);

    internal EngineJobSettings Settings => settings;

    internal JobRegistration? Find(string name)
    {
        if (_registered.TryGetValue(name, out var job)) return job;
        if (_reportedMissing.TryAdd(name, 0))
            logger.LogWarning("No module of this host registers the background job {Job}. Its jobs wait for a host that does.", name);
        return null;
    }

    /// <summary>The jobs of a published workflow wait for a host that has every activity it uses.</summary>
    internal void ReportMissingActivity(string executable, string reason)
    {
        if (_reportedMissing.TryAdd(executable, 0))
            logger.LogWarning("This host cannot run the background jobs of the published workflow {Executable}. They wait for a host that can. {Reason}", executable, reason);
    }

    /// <summary>Ends a job that may be what ended its earlier hosts. Call it before the job's code runs.</summary>
    internal void RefuseLostJob(string job, string runId, int lostAttempts)
    {
        if (lostAttempts < settings.MaxLostAttempts) return;
        logger.LogError("Background job {Job} of workflow run {RunId} is not started again, because {LostAttempts} attempts ended without a result. " +
            "The job may be what ends its host. Its effect outside the workflow may have happened.", job, runId, lostAttempts);
        throw new InvalidOperationException(LostJob.Error);
    }

    /// <summary>The workflow learns only that its job failed, so this is where the cause can be read.</summary>
    internal void ReportFailure(string job, string runId, Exception failure) =>
        logger.LogWarning(failure, "Background job {Job} of workflow run {RunId} failed.", job, runId);

    /// <summary>The wait before a background activity runs again after a retryable fault, or null when the fault ends it.</summary>
    internal TimeSpan? DelayAfterFault(HostedActivityRef activity, int earlierFaults) =>
        activity.ActivationRegistration is ActivityRegistration { Descriptor.Background: { } declared }
            ? Delay(activity.Activity, declared.MaxAttempts, TimeSpan.FromMilliseconds(declared.FirstRetryDelayMilliseconds), earlierFaults)
            : null;

    /// <summary>The wait before a registered job runs again after a failure, or null when the failure ends it.</summary>
    internal TimeSpan? DelayAfterFailure(JobRegistration job, Exception failure, int earlierFailures) =>
        job.Retry is { } declared && declared.IsSafeAfter(failure) ? Delay(job.Name, declared.MaxAttempts, declared.FirstDelay, earlierFailures) : null;

    private TimeSpan? Delay(string job, int declaredAttempts, TimeSpan declaredDelay, int earlierFailures)
    {
        // The module knows whether its job may run twice, so a host cannot turn retries on.
        if (declaredAttempts <= 1) return null;
        var host = settings.ByName.GetValueOrDefault(job);
        var attempts = Math.Min(host?.MaxAttempts ?? declaredAttempts, settings.MaxAttempts ?? int.MaxValue);
        var failures = earlierFailures + 1;
        if (failures >= attempts) return null;

        var first = host?.FirstDelay ?? declaredDelay;
        var longest = first > LongestDoubledDelay ? first : LongestDoubledDelay;
        var doubled = first.TotalMilliseconds * Math.Pow(2, earlierFailures);
        var delay = doubled < longest.TotalMilliseconds ? TimeSpan.FromMilliseconds(doubled) : longest;
        logger.LogWarning("Background job {Job} failed {Failures} of at most {Attempts} times. It runs again after {Delay}, unless its workflow ends first.",
            job, failures, attempts, delay);
        return delay;
    }
}
