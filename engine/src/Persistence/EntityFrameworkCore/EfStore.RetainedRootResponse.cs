using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal static partial class EfStore
{
    internal static async Task<PreparedRootResponse?> ReadRetainedRootResponseAsync(EngineDbContext engine, PreparedRootStart birth, string responseKey,
        CancellationToken token) =>
        await PreparedStarts.IsBornAsync(engine, birth, token)
            ? await engine.Set<RootResponseEntity>().Where(row => row.Reference == birth.Reference && row.ResponseKey == responseKey)
                .Select(row => new PreparedRootResponse(row.CapturedAt, row.Present, row.Payload)).SingleOrDefaultAsync(token)
            : null;
}
