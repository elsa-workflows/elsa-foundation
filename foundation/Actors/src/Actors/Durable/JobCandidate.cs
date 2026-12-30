using Elsa.Actors.Core;

namespace Elsa.Actors.Durable;

/// <summary>The physical actor a host checks when a job belongs to a replaceable schedule.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public readonly record struct JobSource(string Tenant, int Partition, string Actor);

/// <summary>What a host needs to choose a handler, both at offer and at pickup. The worker keeps the ticket and grant.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public readonly record struct JobCandidate(JobSource Source, ActorRef Reference, string ActorType, string Key, string TypeData,
    string? Arguments, long Deadline, string? ActorState, bool Detached)
{
    internal static JobCandidate From(QueuedWorkerDispatch dispatch)
    {
        var job = dispatch.Queued.Job;
        return new(new(job.Tenant, job.Partition, job.Actor), new(dispatch.Binding.Reference), dispatch.Model, job.Key,
            dispatch.Binding.TypeData, dispatch.Arguments, dispatch.Deadline, dispatch.ActorState, dispatch.DetachedOrigin is not null);
    }
}
