using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.PostgreSql;

public static partial class PostgresPreviewHosting
{
    /// <summary>Binds the trusted occurrence relay to an installed tenant, workflow type and schedule actor type.</summary>
    /// <remarks>Shared requests must come from the same database factory and primary actor type.</remarks>
    public static async Task<Contract.IScheduleOccurrenceAdmissions> OpenScheduleOccurrencesAsync(Func<EngineDb> create, Contract.BoundScope tenant,
        string workflowType, string scheduleActorType, PostgresDirectRequests? requests = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(tenant);
        RootAdmission.RequireActorType(workflowType);
        RootSchedules.RequireActorType(scheduleActorType);
        if (workflowType == scheduleActorType)
            throw new ArgumentException("The workflow type must differ from the schedule actor type.", nameof(scheduleActorType));
        requests?.RequireSharedStore(create, workflowType);
        var pressure = requests?.Pressure;
        await using (var db = create())
            if (!db.Database.IsNpgsql()) throw new NotSupportedException("Scheduled workflow occurrences require a PostgreSQL store.");
        var store = new AdmissionStore(create, requests?.Wake);
        await new RootSchedules(store, scheduleActorType).VerifyAsync(cancellationToken);
        if (pressure is null)
            pressure = await EfStore.OpenStandalonePostgresPressureAsync(create, cancellationToken);
        else
            await new EfStore(create, postgres: true) { AdmissionPressure = pressure }.PrimeAdmissionPressureAsync(cancellationToken);
        return new RootSchedules(store, scheduleActorType, pressure).BindOccurrences(tenant, workflowType);
    }
}
