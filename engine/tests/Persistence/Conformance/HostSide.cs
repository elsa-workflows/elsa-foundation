using CoreAdmission = Elsa.Actors.Core.Admission;
using Elsa.Workflows.Engine.Actors;
using Elsa.Actors.Admissions;

namespace Elsa.Workflows.Engine.Persistence.Conformance;

internal interface IWorkflowTestStore
{
    /// <summary>Opens this store as a host does. Stores that only run workers omit this interface.</summary>
    Task<HostSide> OpenHost();
}

/// <summary>What a host gets from its store.</summary>
/// <param name="Deliveries">Takes starts, messages, operator commands, schedules and events.</param>
/// <param name="Reads">Shows the workflows.</param>
/// <param name="Owner">Runs workflows and schedules, hands out jobs and accepts their results.</param>
internal sealed record HostSide(IDeliveryStore Deliveries, IReadStore Reads, JobOwner Owner,
    Func<DirectMessage, CancellationToken, Task<CoreAdmission?>> Send,
    Func<OperatorCommandRequest, CancellationToken, Task<CoreAdmission?>> Operate,
    Func<string, string, Task<TargetSnapshot?>> Read,
    Func<string, string, Func<CancellationToken, Task>, Task> WithLockedRoot)
{
    internal const string Workflow = "workflow";
    internal const string Schedule = "schedule";
    /// <summary>The tenant whose events the host hands on to another system.</summary>
    internal const string OutboxTenant = JobChecks.Tenant;
}

internal sealed record TargetSnapshot(InstanceStatus Status, bool Suspended, TargetMark? Terminal, TargetMark? Park);
internal sealed record TargetMark(long Revision, long At);
