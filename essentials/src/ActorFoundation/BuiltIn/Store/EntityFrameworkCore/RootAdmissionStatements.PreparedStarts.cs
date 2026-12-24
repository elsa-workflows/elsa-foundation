namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>
    /// Pins the root source with the prepared start table for the rest of the current transaction, loading the issuer when
    /// <paramref name="loadIssuer"/> is set.
    /// </summary>
    internal abstract Task<(RootSource Pin, PostgresRootAdmission.PreparedStartSource Source)> PinPreparedStartsAsync(KernelDb db,
        bool loadIssuer, CancellationToken token);

    /// <summary>
    /// Binds a prepared start statement to the pinned <paramref name="pin"/> and <paramref name="source"/>, and to
    /// <paramref name="deadline"/> when it is set.
    /// </summary>
    internal abstract FormattableString BindPreparedStartSource(FormattableString query, RootSource pin,
        PostgresRootAdmission.PreparedStartSource source, long? deadline);
}
