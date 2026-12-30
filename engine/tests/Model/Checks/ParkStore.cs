using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class ParkStore
{
    internal static async Task<IWorkerStore> OpenAsync(string model)
    {
        var file = Path.Combine(Path.GetTempPath(), $"engine-park-ticket-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<EngineDb>().UseSqlite("Data Source=" + file).Options;
        EngineDb Open() => new(options, publicEventHost: new(model));
        await ProductStore.PrepareAsync(Open, CancellationToken.None);
        return new ActorStore(StoreFixture.Create(Open), Open);
    }
}
