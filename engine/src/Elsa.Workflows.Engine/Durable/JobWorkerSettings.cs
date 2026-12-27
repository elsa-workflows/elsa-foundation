using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;
using ActorHandler = Elsa.Actors.Core.IActorType;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>Finds the code that runs a waiting background job.</summary>
public interface IJobHandlers
{
    /// <summary>The handler for <paramref name="job"/>, or null when this host cannot run it. Another host may.</summary>
    ValueTask<JobHandler?> FindAsync(WaitingJob job, CancellationToken token);

    /// <summary>Whether an actor only carries work for the actor that started it. Its job then counts toward that actor's limit.</summary>
    bool CarriesWorkForItsStarter(string actorType, string typeData);
}

/// <summary>How a host runs background jobs.</summary>
/// <param name="Handlers">Finds the code of each job.</param>
/// <param name="Tenants">The tenants whose jobs this host runs.</param>
/// <param name="Pools">The worker pools that this host is in. It runs their jobs, and no others.</param>
/// <param name="OtherPools">More pools that get jobs from the workflows of this host. The host only watches their queues.</param>
/// <param name="JobsPerHost">How many jobs this host runs at once.</param>
/// <param name="JobsPerWorkflow">How many jobs of one workflow run at once, over all hosts.</param>
/// <param name="QueueChanged">Learns when too many jobs of a pool start to wait or none of them runs, and when that ends.</param>
/// <param name="Offer">Passes a job on to another scheduler, or null when this host runs the jobs that it takes.</param>
public sealed record JobWorkerSettings(IJobHandlers Handlers, IReadOnlyList<BoundScope> Tenants, IReadOnlyList<string> Pools,
    IReadOnlyList<string> OtherPools, int JobsPerHost, int JobsPerWorkflow, Action<JobQueueState> QueueChanged,
    Func<JobOffer, CancellationToken, ValueTask>? Offer = null);

/// <summary>The name of a worker pool is up to the host, apart from this one.</summary>
public static class JobPool
{
    /// <summary>The pool of every job and every host without a pool of its own.</summary>
    public const string Default = "default";

    /// <summary>Whether a name has 1 to 64 letters, digits, dashes and underscores. The engine compares names exactly, so a host passes all of them in lower case.</summary>
    public static bool IsName(string name) => name.Length is > 0 and <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

/// <summary>A job that another scheduler may start.</summary>
/// <param name="Reference">Starts the job once, on any host of its pool. A repeated reference does nothing.</param>
/// <param name="Name">The name of the job's handler.</param>
/// <param name="Pool">The worker pool of the job. Only a host in this pool can start it.</param>
public sealed record JobOffer(string Reference, string Name, string Pool);

/// <summary>The jobs of one worker pool, over all hosts.</summary>
/// <param name="IsFull">Whether the host should start fewer of these jobs.</param>
/// <param name="IsStuck">Whether a pool that this host is not in had jobs to start for a while, and ran none.</param>
/// <param name="Waiting">How many jobs wait for a worker. For a pool that this host is not in, only those that a free worker could start.</param>
/// <param name="Running">How many jobs run.</param>
public readonly record struct JobQueueState(string Pool, bool IsFull, bool IsStuck, int Waiting, int Running);

/// <summary>A job that no host runs yet.</summary>
/// <param name="ActorType">The type of the actor that waits for the job.</param>
/// <param name="TypeData">The actor's type data.</param>
/// <param name="Arguments">What the actor passed to the job.</param>
/// <param name="Deadline">When the job times out, in Unix milliseconds of the store's clock.</param>
/// <param name="ScheduleState">The committed state of the actor, when it is a schedule.</param>
public sealed record WaitingJob(string Tenant, string ActorType, ActorRef Actor, string Key, string TypeData, string? Arguments, long Deadline,
    string? ScheduleState = null);

/// <summary>The code that runs one job.</summary>
/// <param name="Actor">Runs the job.</param>
/// <param name="Name">The name that another scheduler knows the job by, or null when the job always runs on the host that takes it.</param>
/// <param name="Schedule">The schedule that the job belongs to. The engine runs a schedule's job only while this schedule is current.</param>
public sealed record JobHandler(ActorHandler Actor, string? Name = null, JobSchedule? Schedule = null);

/// <summary>One schedule of a workflow definition.</summary>
public sealed record JobSchedule(string Definition, string Key);
