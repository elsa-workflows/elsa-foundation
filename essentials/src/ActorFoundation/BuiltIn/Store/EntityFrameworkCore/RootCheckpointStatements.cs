using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using Response = Kernel.Foundation.Hosting.PreparedRootResponse;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations a root checkpoint adds after its turn for one engine (#6350 step 3): the workflow terminal output
/// and the retained root response with their reads; the key locks and clock of a public event publication page;
/// the first root and root turn binders; the shared inline commit; the settlement of a
/// turn's due inputs; the first root image and physical root reads; the root content measure; and the terminal output and
/// value table checks.
/// A member owns one operation's statements, parameters and result reading.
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

    /// <summary>The terminal output captured at <paramref name="endedAt"/> for the root, with its values when requested.</summary>
    internal abstract Task<Contract.ActorTerminalOutput?> ReadTerminalOutputAsync(KernelDb db, string tenant, string reference,
        long endedAt, bool includeValues, CancellationToken token);

    /// <summary>
    /// Measures a root row's content in the database encoding: <paramref name="framing"/> bytes plus the stored lengths of
    /// <paramref name="state"/>, <paramref name="header"/> and <paramref name="jobs"/>.
    /// </summary>
    internal abstract Task<long> MeasureContentAsync(KernelDb db, int framing, string state, string header, string? jobs,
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

    /// <summary>Takes the publication page's event key locks before the fence, on engines that lock keys.</summary>
    internal abstract Task LockPublicationKeysAsync(KernelDb db, string[] keys, CancellationToken token);

    /// <summary>The database clock a publication page checks its deadline against.</summary>
    internal abstract Task<long> ReadPublicationClockAsync(KernelDb db, CancellationToken token);

    /// <summary>
    /// Binds the first checkpoint of a generated root in the turn's transaction: settles its exact creator and qualifies the
    /// Instances row. False rolls the turn back.
    /// </summary>
    internal abstract Task<bool> BindFirstRootAsync(KernelDb db, EfStore.FirstRootCheckpoint first, CancellationToken token);

    /// <summary>
    /// Binds a running root's turn checkpoint in the turn's transaction: settles the turn's inputs at the exact locked revision
    /// and writes the Instances row. False rolls the turn back.
    /// </summary>
    internal abstract Task<bool> BindRootTurnAsync(KernelDb db, EfStore.RootTurnCheckpoint turn, CancellationToken token);

    /// <summary>
    /// Binds the first turns of one shared inline commit, the atomic inline path: admits each start, appends its first journal
    /// entry and qualifies its Instances row in the turn's transaction. False rolls the commit back.
    /// </summary>
    internal abstract Task<bool> BindSharedInlineAsync(KernelDb db, EfStore.InlineRootCheckpoint[] cohort, CancellationToken token);

    /// <summary>
    /// Settles the due FIFO prefix a model turn or a terminal no-turn disposition consumed. False rolls the commit back.
    /// </summary>
    internal abstract Task<bool> SettleRootInputsAsync(KernelDb db, string reference, CreationAddress actor, IReadOnlyList<InboxKey> expected,
        Message[]? expectedEnvelopes, FoundationSelfIssuer? issue, bool suspended, CancellationToken token, bool includePrivateInputs,
        bool parked);

    /// <summary>
    /// Binds the birth join and logical keys of the first root image read.
    /// </summary>
    internal abstract FormattableString BindFirstRootImage(FormattableString query);

    /// <summary>
    /// Completes a physical root read with its state wire, Park time and read clock columns.
    /// </summary>
    internal abstract FormattableString WithPhysicalRootColumns(KernelDb db, FormattableString query);
}
