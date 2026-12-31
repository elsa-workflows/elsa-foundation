using Elsa.Actors.Admissions;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public partial class EngineDb
{
    protected override Task<long?> ReadDeadlineAsync(DbContext context, PreparedRootStart start, CancellationToken token) =>
        PreparedStarts.ReadDeadlineAsync((EngineDbContext)context, start, token);

    protected override Task RecordPreparationAsync(DbContext context, PreparedRootStart start, string? executable, CancellationToken token) =>
        PreparedStarts.RecordAsync((EngineDbContext)context, start, executable, token);

    protected override Task<bool> RemovePreparationAsync(DbContext context, PreparedRootStart start, CancellationToken token) =>
        PreparedStarts.TryRemoveAsync((EngineDbContext)context, start, token);

    protected override async Task<bool> RetainResponseAsync(DbContext engine, string reference, string key, long capturedAt, bool present,
        byte[]? payload, CancellationToken token)
    {
        var kept = await engine.Set<RootResponseEntity>().Where(row => row.Reference == reference).Select(row => row.ResponseKey).SingleOrDefaultAsync(token);
        if (kept is not null) return kept == key;
        engine.Add(new RootResponseEntity
        {
            Reference = reference, ResponseKey = key, CapturedAt = capturedAt, Present = present, Payload = payload
        });
        await engine.SaveChangesAsync(token);
        return true;
    }
}
