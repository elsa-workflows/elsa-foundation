using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations on prepared root starts for one engine (#6350 step 3). A prepared start is the row a held or
/// inline start records before its executable is protected and consumes when its birth is admitted. A member owns one
/// operation's statements, parameters and result reading. <c>bindSource</c> is the caller's engine-specific source check,
/// applied to the member's statement text; an engine that needs none receives null.
/// </summary>
internal abstract class PreparedStartStatements
{
    internal static PreparedStartStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresPreparedStartStatements.Instance
        : db.Database.IsSqlite() ? SqlitePreparedStartStatements.Instance
        : throw new NotSupportedException("Prepared root starts have no statements for this database engine.");

    /// <summary>The engine's text for the <c>/*prepared-only*/</c> placeholder: what keeps a read off inherited tables.</summary>
    internal abstract string PreparedOnly { get; }

    /// <summary>
    /// Records the preparation with the <c>executable</c> label of the start it prepares (#6350), so that
    /// <see cref="HasLiveExecutableAsync"/> sees a start that selected the executable before its birth commits.
    /// </summary>
    internal abstract Task<bool> RecordAsync(KernelDb db, PreparedRootStart stage, string? executable, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource = null);

    /// <summary>Consumes the exact preparation in the transaction that admits its birth.</summary>
    internal abstract Task<bool> ConsumeAsync(KernelDb db, PreparedRootStart stage, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource = null);

    /// <summary>The deadline of the exact preparation, or null when there is none.</summary>
    internal abstract Task<long?> ReadInlineDeadlineAsync(KernelDb db, PreparedRootStart stage, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource);

    /// <summary>
    /// Claims the start's operation receipt until <paramref name="until"/>, unless a receipt still live at <paramref name="now"/>
    /// holds it.
    /// </summary>
    internal abstract Task<bool> ClaimInlineReceiptAsync(KernelDb db, PreparedRootStart stage, long now, long until,
        CancellationToken token, Func<FormattableString, FormattableString>? bindSource);

    /// <summary>Inserts the birth of the prepared root with its <c>executable</c> label.</summary>
    internal abstract Task<bool> InsertInlineBirthAsync(KernelDb db, PreparedRootStart stage, string? executable, long now,
        CancellationToken token, Func<FormattableString, FormattableString>? bindSource);

    /// <summary>Deletes up to 32 of the tenant's preparations whose deadline has passed at <paramref name="now"/>.</summary>
    internal abstract Task<int> PruneAsync(KernelDb db, string tenant, long now, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource = null);

    /// <summary>Whether the exact prepared root was born. The birth outlives its creator, the actor and its receipt.</summary>
    internal abstract Task<bool> HasAcceptedBirthAsync(KernelDb db, PreparedRootStart stage, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource = null);

    /// <summary>
    /// Whether a root of the tenant born with the executable label is not retired: its birth has no retired Instances row,
    /// which includes a birth whose creator has not yet turned, or a preparation still selects it. Null when the pinned root
    /// source is not the installed one.
    /// </summary>
    internal abstract Task<bool?> HasLiveExecutableAsync(KernelDb db, string tenant, string executable, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource = null);

    /// <summary>What the store establishes about the exact prepared root: retired after its birth, never armed, or unresolved.</summary>
    internal abstract Task<RootStartProof> ReadProofAsync(KernelDb db, PreparedRootStart stage, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource = null);
}
