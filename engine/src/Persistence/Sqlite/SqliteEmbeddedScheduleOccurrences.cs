using Elsa.Actors.Durable;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Actors;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Persistence.Sqlite;

public sealed partial class SqliteEmbeddedFoundation
{
    /// <summary>Binds the trusted control transport to the host's chosen auxiliary schedule actor.</summary>
    public Contract.IScheduleRootControls BindScheduleControls(string scheduleActorType) => BindSchedules(scheduleActorType, null);

    /// <summary>Binds the trusted occurrence relay to this installed file and tenant.</summary>
    public Contract.IScheduleOccurrenceAdmissions BindScheduleOccurrences(ActorCore.BoundScope tenant, string scheduleActorType)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return BindSchedules(scheduleActorType, requests.Value).BindOccurrences(tenant, actorType);
    }

    // The owner's workers ask this, also while the owner stops, so the read does not keep the reply edge open.
    internal ValueTask<bool> MatchesScheduleAsync(JobSource job, ActorCore.ActorRef actor, JobSchedule schedule,
        string scheduleActorType, CancellationToken token) =>
        new(BindSchedules(scheduleActorType, requests.Value, holdReplyEdge: false).OwnsJobAsync(job, actor.Id, schedule, token));

    private RootSchedules BindSchedules(string scheduleActorType, SqliteEmbeddedHosting.SqliteDirectRequests? shared, bool holdReplyEdge = true)
    {
        RootSchedules.RequireActorType(scheduleActorType);
        if (scheduleActorType == actorType)
            throw new ArgumentException("The schedule actor type must differ from the workflow type.", nameof(scheduleActorType));
        var store = new SqliteEmbeddedHosting.SqliteFileStore(InstalledPath, actorType, shared, holdReplyEdge);
        return new(store, scheduleActorType, shared?.Pressure);
    }
}
