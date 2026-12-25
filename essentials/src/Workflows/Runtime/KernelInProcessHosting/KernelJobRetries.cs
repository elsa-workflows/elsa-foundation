using Elsa.Activities;
using Kernel.Native;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>Decides whether and when a failed job runs again, from what its module declares and what this host allows.</summary>
internal sealed class KernelJobRetries(KernelJobSettings settings, ILogger<KernelJobRetries> logger)
{
    private static readonly TimeSpan LongestDoubledDelay = TimeSpan.FromMinutes(5);

    /// <summary>The wait before a background activity runs again after a retryable fault, or null when the fault ends it.</summary>
    internal TimeSpan? DelayAfterFault(HostedActivityRef activity, int earlierFaults) =>
        activity.ActivationRegistration is ActivityRegistration { Descriptor.Background: { } declared }
            ? DelayAfterFailure(activity.Activity, declared.MaxAttempts, TimeSpan.FromMilliseconds(declared.FirstRetryDelayMilliseconds), earlierFaults)
            : null;

    private TimeSpan? DelayAfterFailure(string job, int declaredAttempts, TimeSpan declaredDelay, int earlierFailures)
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
        logger.LogWarning("Background job {Job} failed {Failures} of at most {Attempts} times. It runs again after {Delay}, unless its workflow or its deadline ends first.",
            job, failures, attempts, delay);
        return delay;
    }
}
