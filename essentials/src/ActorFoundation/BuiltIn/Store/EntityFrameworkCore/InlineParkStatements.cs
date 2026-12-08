using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of an inline root's promotion for one engine (#6350 step 3): the database clock and the Park
/// binding of the inputs the root kept in memory. A member owns one operation's statements, parameters and result reading.
/// </summary>
internal abstract class InlineParkStatements
{
    internal static InlineParkStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresInlineParkStatements.Instance
        : db.Database.IsSqlite() ? SqliteInlineParkStatements.Instance
        : throw new NotSupportedException("Inline promotion has no statements for this database engine.");

    /// <summary>The database clock in Unix milliseconds.</summary>
    internal abstract Task<long> ReadClockAsync(KernelDb db, CancellationToken token);

    /// <summary>
    /// Enqueues the root's Park inputs <paramref name="inputs"/> (a JSON array of id, kind, payload, due and position) as private
    /// self rows in position order, bound to the prepared start source by <paramref name="bindSource"/>. Inputs due by
    /// <paramref name="at"/> are kept as arrived. Returns how many it wrote.
    /// </summary>
    internal abstract Task<int> InsertParkInputsAsync(KernelDb db, string actor, int partition, long at, string inputs,
        Func<FormattableString, FormattableString>? bindSource, CancellationToken token);

    /// <summary>
    /// The root's private self rows <paramref name="ids"/> in sequence order: kept as arrived when due by <paramref name="at"/>,
    /// otherwise pending and unkept.
    /// </summary>
    internal abstract Task<MessageEntity[]> ReadParkInputsAsync(KernelDb db, string actor, int partition, long at, string[] ids,
        CancellationToken token);
}
