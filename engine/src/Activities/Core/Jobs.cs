using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Activities;

/// <summary>
/// One kind of background job: its name, and the types of its arguments and its result. A module declares it once, for the handler
/// that runs the job and for the activities that ask for it.
/// </summary>
public sealed class JobType<TArguments, TResult>
{
    /// <param name="name">Unique among all modules of a host, and stored with every job. Hosts use it in their settings.</param>
    public JobType(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    public string Name { get; }

    /// <summary>Reads the job's result from the payload that resumes the activity.</summary>
    public TResult? ReadResult(JsonElement? payload) => ActivityValues.FromJson<TResult>(payload);
}

/// <summary>Runs the jobs of one type. Each attempt gets a service scope and a handler of its own.</summary>
/// <remarks>A job can run more than once, so a handler passes <see cref="JobContext.EffectKey"/> on to the systems it changes.</remarks>
public interface IJobHandler<in TArguments, TResult>
{
    ValueTask<TResult> RunAsync(TArguments arguments, JobContext context, CancellationToken cancellationToken);
}

/// <summary>What a handler knows about its job.</summary>
/// <param name="WaitId">The wait that the job resumes, or null when no activity waits for it.</param>
/// <param name="EffectKey">The same for every attempt at this job, and different for every other job.</param>
/// <param name="Attempt">The number of this attempt, from 1. It also counts attempts that were lost with their host.</param>
public sealed record JobContext(string RunId, string ActivityId, string? WaitId, string EffectKey, int Attempt)
{
    /// <summary>
    /// How many earlier attempts started and ended without a result, because their host was lost or gave the job back. Each of them may
    /// have had its outside effect, and a host that only froze may still have it.
    /// </summary>
    public int LostAttempts { get; init; }
}

/// <summary>Lets a job run again after a failure that its module knows to be safe to repeat.</summary>
/// <remarks>A job that runs out of time is not run again.</remarks>
/// <param name="isSafe">Whether the job may run again after this exception of its handler.</param>
public sealed class JobRetry(Func<Exception, bool> isSafe)
{
    private readonly Func<Exception, bool> _isSafe = isSafe ?? throw new ArgumentNullException(nameof(isSafe));

    /// <summary>How often the job runs at most. A host can change the number.</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>The wait before the second attempt. It doubles with every further attempt.</summary>
    public TimeSpan FirstDelay { get; init; } = TimeSpan.FromMilliseconds(BackgroundPlacement.DefaultFirstRetryDelayMilliseconds);

    public bool IsSafeAfter(Exception failure) => _isSafe(failure);
}

/// <summary>A job that a module registered with <c>AddJob</c>, for the host that runs it.</summary>
public sealed class JobRegistration
{
    private readonly Func<IServiceProvider, JsonElement?, JobContext, CancellationToken, ValueTask<Func<JsonElement?>>> _run;

    internal JobRegistration(string name, JobRetry? retry,
        Func<IServiceProvider, JsonElement?, JobContext, CancellationToken, ValueTask<Func<JsonElement?>>> run) => (Name, Retry, _run) = (name, retry, run);

    public string Name { get; }
    public JobRetry? Retry { get; }

    /// <summary>
    /// Runs the handler from the service scope. Reading its result as JSON is a separate step, because it can fail when the job has
    /// done its work.
    /// </summary>
    public ValueTask<Func<JsonElement?>> RunAsync(IServiceProvider services, JsonElement? arguments, JobContext context,
        CancellationToken cancellationToken) => _run(services, arguments, context, cancellationToken);
}

/// <summary>Registers the background jobs of a module.</summary>
public static class JobServiceCollectionExtensions
{
    /// <param name="retry">Which failures are safe to retry. Without it, a failed job is not run again.</param>
    public static IServiceCollection AddJob<TArguments, TResult, THandler>(this IServiceCollection services,
        JobType<TArguments, TResult> type, JobRetry? retry = null) where THandler : class, IJobHandler<TArguments, TResult>
    {
        if (retry is { MaxAttempts: < 1 } || retry?.FirstDelay < TimeSpan.Zero)
            throw new ArgumentException($"The job '{type.Name}' declares fewer than one attempt or a negative retry delay.", nameof(retry));
        if (services.Any(service => service.ImplementationInstance is JobRegistration other && other.Name == type.Name))
            throw new InvalidOperationException($"The job '{type.Name}' is registered twice.");
        services.TryAddScoped<THandler>();
        return services.AddSingleton(new JobRegistration(type.Name, retry, async (scope, arguments, context, token) =>
        {
            var result = await scope.GetRequiredService<THandler>().RunAsync(ActivityValues.FromJson<TArguments>(arguments)!, context, token);
            return () => ActivityValues.ToJson(result);
        }));
    }
}
