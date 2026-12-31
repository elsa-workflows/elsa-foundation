using Elsa.Actors.Durable;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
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
/// <param name="StopGrace">How long a running job gets to finish once the engine stops. After that it is cancelled and another host runs it again.</param>
/// <param name="HostStopping">Cancels when the host begins to stop. From then on it takes no more jobs, also while the engine still runs.</param>
/// <param name="PoolsByGroup">The pools for the jobs that name none, by the number of the partition group that their workflow is in.</param>
public sealed record JobWorkerSettings(IJobHandlers Handlers, IReadOnlyList<BoundScope> Tenants, IReadOnlyList<string> Pools,
    IReadOnlyList<string> OtherPools, int JobsPerHost, int JobsPerWorkflow, Action<JobQueueState> QueueChanged,
    TimeSpan StopGrace, Func<JobOffer, CancellationToken, ValueTask>? Offer = null, CancellationToken HostStopping = default,
    IReadOnlyDictionary<int, string>? PoolsByGroup = null);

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
