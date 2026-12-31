using Elsa.Actors.Core;
using ContractActor = Elsa.Actors.Core.IActorType;

namespace Elsa.Actors.Durable;

/// <summary>The actor that runs a job and the name to offer to a scheduler, if any.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public readonly record struct JobRoute(ContractActor Actor, string? Name = null);

/// <summary>Shares a host's job limits and handler selection across all of its owners.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class ActorJobHost
{
    internal JobWorkers Workers { get; }

    internal ActorJobHost(JobWorkers workers) => Workers = workers;

    /// <summary>Creates one host. The lookup can decline work that belongs to a different host. No job starts once <paramref name="hostStopping"/> cancels.</summary>
    public ActorJobHost(IReadOnlyList<string> tenants, string? stateForActorType,
        Func<JobCandidate, CancellationToken, ValueTask<JobRoute?>> find, int jobsPerHost, int jobsPerWorkflow,
        Func<string, string, bool> carriesWorkForItsStarter, Action<JobQueueState>? queueChanged = null,
        Func<JobOffer, CancellationToken, ValueTask>? offer = null, IReadOnlyList<string>? pools = null, IReadOnlyList<string>? otherPools = null,
        CancellationToken hostStopping = default, IReadOnlyDictionary<int, string>? poolsByGroup = null)
    {
        ArgumentNullException.ThrowIfNull(find);
        ArgumentNullException.ThrowIfNull(carriesWorkForItsStarter);
        Workers = new(tenants, stateForActorType, (dispatch, token) => find(JobCandidate.From(dispatch), token),
            jobsPerHost, jobsPerWorkflow, queueChanged: queueChanged, offer: offer, pools: pools, otherPools: otherPools, hostStopping: hostStopping)
            { CarriesWorkForItsStarter = carriesWorkForItsStarter, PoolsByGroup = poolsByGroup };
    }

    /// <summary>Runs a job previously offered to another scheduler, after checking eligibility again.</summary>
    public Task RunOfferedAsync(string reference, CancellationToken abandon) => Workers.RunOfferedAsync(reference, abandon);

    /// <summary>How many jobs this host runs now.</summary>
    public int Running => Workers.Running;

    /// <summary>Stops accepting jobs, gives work in progress time to finish, and returns how many jobs it then cancelled.</summary>
    public Task<int> DrainAsync(TimeSpan grace, CancellationToken token) => Workers.DrainAsync(grace, token);
}
