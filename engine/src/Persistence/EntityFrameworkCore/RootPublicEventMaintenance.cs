namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>What a host does in the background for published events: deliver kept ones to new waits, and delete expired ones.</summary>
internal static class RootPublicEventMaintenance
{
    internal enum Work { CatchUp, Cleanup }

    internal static async Task RunAsync(Func<Work, CancellationToken, Task<bool>> step, Action<Exception> report, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var progressed = false;
            try
            {
                progressed = await step(Work.CatchUp, stop);
                progressed |= await step(Work.Cleanup, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception error) { report(error); }
            await Task.Delay(progressed ? TimeSpan.FromMilliseconds(20) : TimeSpan.FromSeconds(1), stop);
        }
    }
}
