using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of owned root children for one engine (#6350 step 3): the issuer key read, the child starts and
/// inputs a parent turn binds, the final notice to a parent, the ended parent's registry close, the paged child cascade, and
/// the child birth proof with its read snapshot. A member owns one operation's statements, parameters and result reading.
/// </summary>
internal abstract class RootChildStatements
{
    internal sealed record StoredCascade(long Revision, int Cursor, string Children, string? Jobs);

    internal static RootChildStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootChildStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootChildStatements.Instance
        : throw new NotSupportedException("Owned root children have no statements for this database engine.");

    /// <summary>
    /// Records each child birth of <paramref name="envelopes"/> with its creator in the child's inbox, in envelope order.
    /// Returns whether all <paramref name="count"/> were written.
    /// </summary>
    internal abstract Task<bool> InsertStartsAsync(KernelDb db, string tenant, string envelopes, int count, CancellationToken token);

    /// <summary>
    /// Enqueues each input of <paramref name="envelopes"/> on its child while the child is live under its sender or still a
    /// pending creator. Returns how many it wrote.
    /// </summary>
    internal abstract Task<int> InsertInputsAsync(KernelDb db, string tenant, string envelopes, CancellationToken token);

    /// <summary>
    /// Enqueues the child's <paramref name="notice"/> with its <paramref name="stored"/> header on the parent while the parent is
    /// live, or ended with a registry and the notice is <paramref name="final"/>. Returns how many it wrote.
    /// </summary>
    internal abstract Task<int> InsertNoticeAsync(KernelDb db, string tenant, Message notice, string stored, bool final,
        CancellationToken token);

    /// <summary>
    /// The ended root's Instances row at its terminal revision, held until the transaction ends, or null when the root is not
    /// ended there.
    /// </summary>
    internal abstract Task<InstanceEntity?> ReadEndedRegistryAsync(KernelDb db, EfStore.WorkerRoot root, CancellationToken token);

    /// <summary>
    /// Writes <paramref name="registry"/> as the ended root's child registry while <paramref name="actor"/>'s revision and
    /// registry are current. Returns how many it changed.
    /// </summary>
    internal abstract Task<int> WriteEndedRegistryAsync(KernelDb db, EfStore.WorkerRoot root, InstanceEntity actor,
        List<CreationAddress> registry, CancellationToken token);

    /// <summary>Records the parent's pending cascade over <paramref name="children"/> from <paramref name="cursor"/>.</summary>
    internal abstract Task<int> OpenCascadeAsync(KernelDb db, string reference, long revision, int cursor, string children,
        string? jobs, CancellationToken token);

    /// <summary>Enqueues the cascade control <paramref name="id"/> on the parent. Returns how many it wrote.</summary>
    internal abstract Task<int> EnqueueCascadeAsync(KernelDb db, EfStore.WorkerRoot parent, string id, CancellationToken token);

    /// <summary>The parent's pending cascade, held until the transaction ends, or null.</summary>
    internal abstract Task<StoredCascade?> ReadCascadeAsync(KernelDb db, string reference, CancellationToken token);

    /// <summary>Deletes the pending cascade at <paramref name="revision"/> and <paramref name="cursor"/>. Returns how many it deleted.</summary>
    internal abstract Task<int> DeleteCascadeAsync(KernelDb db, string reference, long revision, int cursor, CancellationToken token);

    /// <summary>Moves the pending cascade from <paramref name="cursor"/> to <paramref name="next"/>. Returns how many it changed.</summary>
    internal abstract Task<int> AdvanceCascadeAsync(KernelDb db, string reference, long revision, int cursor, int next,
        CancellationToken token);

    /// <summary>
    /// Runs <paramref name="confirm"/> with the root issuer key in the read snapshot of the birth proof.
    /// </summary>
    internal abstract Task<FoundationChildBirthProof> ConfirmBirthAsync(KernelDb db,
        Func<byte[], Task<FoundationChildBirthProof>> confirm, CancellationToken token);

    /// <summary>
    /// Proves the issued child birth: 1 when the child's exact birth retired after its terminal delete, 2 when it can never be
    /// born under <paramref name="epoch"/>, else 0. A missing parent proves nothing, because the first turn of a run pins its
    /// children before its own rows exist.
    /// </summary>
    internal abstract Task<int> ReadBirthProofAsync(KernelDb db, FoundationChildIssuance birth, string tenant, string child, int partition,
        long epoch, string parent, string creator, CancellationToken token);
}
