namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    internal async Task<bool> CanRetryParkDeliveryAsync(string tenant, string reference, FoundationParkMark mark, CancellationToken token)
    {
        await using var db = create();
        await using var pin = await BeginPinnedRootOperationAsync(db, token);
        return await ParkReader.CanRetryAsync(db, tenant, reference, mark, token);
    }
}
