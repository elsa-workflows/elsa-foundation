using Kernel.EntityFramework;
using Microsoft.EntityFrameworkCore;

namespace Kernel.Native.Run;

// S7 (#4229): the composed-set guards (S2 to S5a) also run against the shipped format's capability set. Their own unshipped
// format numbers stay, so a shipped profile still refuses their markers; the checks use the current shipped capabilities.
internal static class ShippedComposition
{
    internal static async Task InstallHistoryAsync(EfStore store, Func<KernelDb> open, PostgresRootAdmission admission, bool shipped, CancellationToken token)
    {
        if (shipped)
        {
            await ProductStore.PrepareAsync(open, token);
            return;
        }
        await store.CreateAsync(1);
        await admission.InstallAsync(token);
        await store.InstallRootWorkflowHistoryAsync(token);
    }

    /// <summary>Binds an owner's partition after initializing the selected profile's self-send, job and child capabilities.</summary>
    internal static async Task<(EfStore.WorkerRoots Scope, int Count)> BindWorkerPartitionAsync(EfStore store, Func<KernelDb> open, int partition,
        CancellationToken stop)
    {
        bool jobs;
        bool selfSends;
        await using (var db = open())
        {
            jobs = db.UsesRootJobProtocol;
            selfSends = db.UsesRootSelfProtocol;
        }
        if (selfSends && store.RootSelfIssuer is null) await store.EnableRootSelfSendsAsync(stop);
        if (jobs) await store.EnableRootJobsAsync(stop);
        await store.EnableRootChildrenAsync(stop);
        return await store.BindWorkerPartitionAsync(partition, stop);
    }

    /// <summary>
    /// The shipped profile journals through its owned writer (#6428). Binding refuses EF SaveChanges (#6140) and leaves
    /// every admitted input unmarked and no root row. The caller has admitted at least one input.
    /// </summary>
    internal static async Task RefusesEfWriterAsync(EfStore store, Func<KernelDb> open, CancellationToken stop)
    {
        try
        {
            await BindWorkerPartitionAsync(store, open, 0, stop);
        }
        catch (NotSupportedException error) when (error.Message.StartsWith("Qualified checkpoints require", StringComparison.Ordinal))
        {
            await using var db = open();
            if (!await db.Messages.AnyAsync(stop) ||
                await db.Messages.AnyAsync(row => row.Seen != 0 || row.Attempts != 0 || row.Trial != 0 || row.Done, stop) ||
                await db.Instances.AnyAsync(stop))
                throw new InvalidOperationException("The refused EF writer left an inbox mark or a root row.");
            Console.WriteLine("ok the shipped profile refuses the EF writer at binding, before any inbox mark or root row");
            return;
        }
        throw new InvalidOperationException("The shipped profile bound the EF SaveChanges writer.");
    }
}
