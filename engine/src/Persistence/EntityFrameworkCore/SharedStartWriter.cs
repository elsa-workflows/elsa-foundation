using System.Data.Common;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EfStore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Saves workflows that start and run their first turn in one commit, which other workflows can share. The commit has already written the turns'
/// journals and timers.
/// </summary>
internal static class SharedStartWriter
{
    /// <summary>
    /// False when a start is late, or when its operation has a receipt, also an expired one. The caller then rolls back and starts the workflow in
    /// the ordinary way, which reads that receipt.
    /// </summary>
    internal static async Task<bool> TrySaveAsync(EngineDb db, InlineRootCheckpoint[] starts, CancellationToken token)
    {
        var issuer = db.SharedInlineIssuerKey ?? throw new StoreFormatException("The first-turn checkpoint has not read the root issuer.");
        // The deadline was issued from this host's clock, so it is checked against this host's clock. Comparing it with the database clock would
        // refuse every start when the two clocks are further apart than the budget.
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (starts.Any(start => HasLostLease(start) || start.Stage.Deadline <= now ||
                PreparedStartRules.Verify(issuer, start.Scope, new(start.Stage.Reference), start.Issuance) != start.Stage))
            return false;

        var dialect = EngineDialect.For(db);
        await using var engine = dialect.Open(db);
        foreach (var start in starts)
        {
            PreparedStarts.AddReceipt(engine, start.Stage, db.FencedAt + start.ReceiptWindow);
            PreparedStarts.AddBirth(engine, start.Stage, StartLabels.Executable(start.First.Creator.Start));
            FirstTurnWriter.AddWorkflow(db, engine, start.First);
        }
        try { await AddedRows.SaveAsync(db, engine, token); }
        catch (DbException error) when (EfRelationalExceptionClassifier.IsUniqueConstraintViolation(error)) { return false; }
        return !starts.Any(HasLostLease);
    }

    private static bool HasLostLease(InlineRootCheckpoint start) => start.LeaseRemaining?.Invoke() <= TimeSpan.Zero;
}
