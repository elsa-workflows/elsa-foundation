namespace Kernel.EntityFramework;

internal static partial class RootPublicEventStarts
{
    internal sealed record CatchUpKey(bool SourceReady, string? Tenant, string? Key, string? Wait, string? Registration);

    internal enum MaintenanceWork { Start, Live, Cleanup }

    // A cleanup step takes one publication, and a store publishes more of them in a second than there are rounds.
    private const int CleanupsPerRound = 20;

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
                for (var cleanup = 0; cleanup < CleanupsPerRound && await step(MaintenanceWork.Cleanup, stop); cleanup++) progressed = true;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception error) { report(error); }
            await Task.Delay(progressed ? TimeSpan.FromMilliseconds(20) : TimeSpan.FromSeconds(1), stop);
        }
    }

    internal static async Task<CatchUpKey?> FindCatchUpAsync(KernelDb db, Func<FormattableString, FormattableString>? bind,
        CancellationToken token)
    {
        if (await RootPublicEventHost.ReadAsync(db, bind, token) is { ProtectsStarts: true }) return null;
        var next = await EventStartStatements.For(db).FindCatchUpAsync(db, bind, token);
        RequireSource(next.SourceReady);
        return next.Registration is null ? null : next;
    }

    // The caller holds the same key lock as publish, registration and cleanup. FindCatchUp only picks a key.
    internal static async Task<bool> CatchUpAsync(KernelDb db, CatchUpKey target, Func<FormattableString, FormattableString>? bind,
        CancellationToken token)
    {
        if (await RootPublicEventHost.ReadAsync(db, bind, token) is { ProtectsStarts: true }) return false;
        RequireTransaction(db, bind);
        var statements = EventStartStatements.For(db);
        var step = await statements.ReadCatchUpStepAsync(db, target, bind, token);
        RequireSource(step.SourceReady);
        if (step.Registration is null) return false;
        if (step.Occurrence is { } occurrence)
        {
            var captured = await statements.CaptureCatchUpAsync(db, target, step.Ordinal, step.Registration, bind, token);
            RequireSource(captured == 1);
            await DispatchAsync(db, target.Tenant!, occurrence, step.KeepUntil!.Value, bind, token, rememberDelivery: true);
        }
        RequireSource(await statements.AdvanceCatchUpAsync(db, target, step.Registration, step.After,
            step.Ordinal ?? step.PageEnd ?? step.Through, bind, token) == 1);
        return true;
    }
}
