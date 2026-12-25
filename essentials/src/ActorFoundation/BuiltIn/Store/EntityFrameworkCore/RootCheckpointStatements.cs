using Microsoft.EntityFrameworkCore;
using Response = Kernel.Foundation.Hosting.PreparedRootResponse;

namespace Kernel.EntityFramework;

/// <summary>
/// What a workflow's checkpoint adds to its turn, in the SQL of one database: the output of a workflow that ended, the response it keeps,
/// and the first turns that share one commit.
/// </summary>
internal abstract class RootCheckpointStatements
{
    internal static RootCheckpointStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootCheckpointStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootCheckpointStatements.Instance
        : throw new NotSupportedException("Root checkpoints have no statements for this database engine.");

    /// <summary>
    /// Records <paramref name="output"/> for the finished <paramref name="root"/> at <paramref name="revision"/>, returning the
    /// number of rows written: one when the committed history and actor checkpoint match.
    /// </summary>
    internal abstract Task<int> InsertTerminalOutputAsync(KernelDb db, EfStore.WorkerRoot root, long revision, TerminalOutput output,
        CancellationToken token);

    /// <summary>Whether the root's first birth and its actor checkpoint at <paramref name="revision"/> are in place.</summary>
    internal abstract Task<bool> HasCheckpointedBirthAsync(KernelDb db, EfStore.WorkerRoot root, long revision, bool retired,
        CancellationToken token);

    /// <summary>Retains <paramref name="response"/> for the root unless one is retained already, returning the rows written.</summary>
    internal abstract Task<int> InsertRetainedResponseAsync(KernelDb db, string reference, RetainedRootResponse response,
        CancellationToken token);

    /// <summary>Whether the root retains a response under <paramref name="responseKey"/>.</summary>
    internal abstract Task<bool> HasRetainedResponseAsync(KernelDb db, string reference, string responseKey, CancellationToken token);

    /// <summary>The response the root retains under <paramref name="responseKey"/>, or null.</summary>
    internal abstract Task<Response?> ReadRetainedResponseAsync(KernelDb db, string reference, string responseKey, CancellationToken token);

    /// <summary>
    /// Binds the first turns of one shared inline commit, the atomic inline path: admits each start, appends its first journal
    /// entry and qualifies its Instances row in the turn's transaction. False rolls the commit back.
    /// </summary>
    internal abstract Task<bool> BindSharedInlineAsync(KernelDb db, EfStore.InlineRootCheckpoint[] cohort, CancellationToken token);

    /// <summary>
    /// Completes a physical root read with its state wire, Park time and read clock columns.
    /// </summary>
    internal abstract FormattableString WithPhysicalRootColumns(KernelDb db, FormattableString query);
}
