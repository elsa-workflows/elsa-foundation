using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Microsoft.Data.Sqlite;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.Sqlite;

public sealed partial class SqliteEmbeddedFoundation
{
    /// <summary>Binds the trusted control transport to the host's chosen auxiliary schedule actor.</summary>
    public Contract.IScheduleRootControls BindScheduleControls(string scheduleActorType) => BindSchedules(scheduleActorType, null);

    /// <summary>Binds the trusted occurrence relay to this installed file and tenant.</summary>
    public Contract.IScheduleOccurrenceAdmissions BindScheduleOccurrences(Contract.BoundScope tenant, string scheduleActorType)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return BindSchedules(scheduleActorType, requests.Value).BindOccurrences(tenant, actorType);
    }

    // The owner's workers ask this, also while the owner stops, so the read does not keep the reply edge open.
    internal ValueTask<bool> MatchesScheduleAsync(WorkerJobIdentity job, ActorCore.ActorRef actor, JobSchedule schedule,
        string scheduleActorType, CancellationToken token) =>
        new(BindSchedules(scheduleActorType, requests.Value, holdReplyEdge: false).OwnsJobAsync(job, actor.Id, schedule, token));

    private RootSchedules BindSchedules(string scheduleActorType, SqliteEmbeddedHosting.SqliteDirectRequests? shared, bool holdReplyEdge = true)
    {
        RootSchedules.RequireActorType(scheduleActorType);
        if (scheduleActorType == actorType)
            throw new ArgumentException("The schedule actor type must differ from the workflow type.", nameof(scheduleActorType));
        var store = new SqliteEmbeddedHosting.ScheduleStore(InstalledPath, actorType, shared, holdReplyEdge);
        return new(store, scheduleActorType, shared?.Pressure);
    }
}

public static partial class SqliteEmbeddedHosting
{
    /// <summary>Schedules in one SQLite file. Each transaction holds the file only while it runs.</summary>
    internal sealed class ScheduleStore(string databasePath, string workflowType, SqliteDirectRequests? requests, bool holdReplyEdge)
        : IRootScheduleStore
    {
        public Task<T> ReadAsync<T>(Func<IRootScheduleTransaction, CancellationToken, Task<T>> work, CancellationToken token) =>
            RunAsync(work, writing: false, token);

        public Task<T> WriteAsync<T>(Func<IRootScheduleTransaction, CancellationToken, Task<T>> work, CancellationToken token) =>
            RunAsync(work, writing: true, token);

        private async Task<T> RunAsync<T>(Func<IRootScheduleTransaction, CancellationToken, Task<T>> work, bool writing, CancellationToken token)
        {
            try
            {
                using var file = AcquireResolvedFile(ResolveFilePath(databasePath), forRuntime: false, requests, token, out _, holdReplyEdge)!;
                requests?.RequireBinding(file.Path, workflowType);
                IRootScheduleStore store = new AdmissionStore(() => new EngineDb(file.Options));
                return writing ? await store.WriteAsync(work, token) : await store.ReadAsync(work, token);
            }
            catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6)
            {
                token.ThrowIfCancellationRequested();
                throw new TimeoutException("SQLite schedule access could not acquire its store lock.", error);
            }
        }
    }
}
