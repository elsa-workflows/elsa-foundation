namespace Kernel.EntityFramework;

internal static partial class RootPublicEventStarts
{
    internal sealed record CatchUpKey(string Tenant, string Key, string Wait, string Registration);

    internal enum MaintenanceWork { Start, Live, Cleanup }

    internal static async Task RunMaintenanceAsync(Func<MaintenanceWork, CancellationToken, Task<bool>> step, Action<Exception> report,
        CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var progressed = false;
            try
            {
                progressed = await step(MaintenanceWork.Start, stop);
                progressed |= await step(MaintenanceWork.Live, stop);
                progressed |= await step(MaintenanceWork.Cleanup, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception error) { report(error); }
            await Task.Delay(progressed ? TimeSpan.FromMilliseconds(20) : TimeSpan.FromSeconds(1), stop);
        }
    }

    internal static async Task<CatchUpKey?> FindCatchUpAsync(KernelDb db, CancellationToken token)
    {
        return await RootPublicEventHost.ReadAsync(db, token) is { ProtectsStarts: true }
            ? null : await EventStartStatements.For(db).FindCatchUpAsync(db, token);
    }

    // The caller holds the same key lock as publish, registration and cleanup. FindCatchUp only picks a key.
    internal static async Task<bool> CatchUpAsync(KernelDb db, CatchUpKey target, CancellationToken token)
    {
        if (await RootPublicEventHost.ReadAsync(db, token) is { ProtectsStarts: true }) return false;
        RequireTransaction(db);
        var statements = EventStartStatements.For(db);
        var step = await statements.ReadCatchUpStepAsync(db, target, token);
        if (step is null) return false;
        if (step.Occurrence is { } occurrence)
        {
            var captured = await statements.CaptureCatchUpAsync(db, target, step.Ordinal, step.Registration, token);
            RequireWritten(captured == 1);
            await DispatchAsync(db, target.Tenant, occurrence, step.KeepUntil!.Value, token, rememberDelivery: true);
        }
        RequireWritten(await statements.AdvanceCatchUpAsync(db, target, step.Registration, step.After,
            step.Ordinal ?? step.PageEnd ?? step.Through, token) == 1);
        return true;
    }
}
