using Kernel.Foundation.Hosting;

namespace Kernel.EntityFramework;

internal static class RootPreparedStarts
{
    internal static async Task<bool> AdmitInlineBirthAsync(KernelDb db, PreparedRootStart stage, string? executable, long now, long until,
        CancellationToken token, bool requiresPreparation = true)
    {
        var statements = PreparedStartStatements.For(db);
        if (now >= stage.Deadline || requiresPreparation && !await statements.ConsumeAsync(db, stage, token)) return false;

        // The receipt references the birth, so the birth comes first. The birth already refuses an operation with a live
        // receipt. Claiming the receipt decides between two starts of one operation that both passed that check.
        return await statements.InsertInlineBirthAsync(db, stage, executable, now, token) &&
            await statements.ClaimInlineReceiptAsync(db, stage, now, until, token);
    }
}
