using Kernel.Foundation.Hosting;

namespace Kernel.EntityFramework;

/// <summary>
/// The rows of protected starts that both engines read and write through <see cref="PreparedStartStatements"/> and
/// <see cref="RootEventStarts"/>. An engine adds its births.
/// </summary>
internal abstract class EfProtectedStartTransaction(KernelDb db, IRootStartTransaction births) : IProtectedStartTransaction
{
    private readonly PreparedStartStatements _statements = PreparedStartStatements.For(db);

    private protected KernelDb Database => db;

    public Task<RootIssuer> ReadIssuerAsync(CancellationToken token) => births.ReadIssuerAsync(token);

    public Task<long> ReadClockAsync(CancellationToken token) => births.ReadClockAsync(token);

    public Task<string?> FindStartedAsync(string tenant, string operationDigest, CancellationToken token) =>
        births.FindStartedAsync(tenant, operationDigest, token);

    public Task<string?> TryCreateRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor, CancellationToken token) =>
        births.TryCreateRootAsync(tenant, operationDigest, root, keepFor, token);

    public Task<string?> FindEventStartedAsync(string tenant, string target, StartSpec start, bool settling, CancellationToken token) =>
        RootEventStarts.CheckTargetAsync(db, tenant, target, start, settling, token);

    public Task SettleEventAsync(string tenant, string target, StartSpec start, PreparedRootStart prepared, CancellationToken token) =>
        RootEventStarts.SettleAsync(db, tenant, target, start, prepared, token);

    public Task DropEventAsync(string tenant, string target, CancellationToken token) => RootEventStarts.DropAsync(db, tenant, target, token);

    public async Task RecordPreparationAsync(PreparedRootStart prepared, string? executable, CancellationToken token)
    {
        if (!await _statements.RecordAsync(db, prepared, executable, token))
            throw new StoreFormatException("The root preparation was not recorded.");
    }

    public Task<bool> TryRemovePreparationAsync(PreparedRootStart prepared, CancellationToken token) =>
        _statements.ConsumeAsync(db, prepared, token);

    public Task<bool> IsBornAsync(PreparedRootStart prepared, CancellationToken token) =>
        _statements.HasAcceptedBirthAsync(db, prepared, token);

    public Task<RootStartProof> ReadProofAsync(PreparedRootStart prepared, CancellationToken token) =>
        _statements.ReadProofAsync(db, prepared, token);

    public Task<bool> HasLiveExecutableAsync(string tenant, string executable, CancellationToken token) =>
        _statements.HasLiveExecutableAsync(db, tenant, executable, token);

    public Task<PreparedRootResponse?> ReadResponseAsync(PreparedRootStart prepared, string key, CancellationToken token) =>
        EfStore.ReadRetainedRootResponseAsync(db, prepared, key, token);

    public Task<int> RemoveExpiredPreparationsAsync(string tenant, long now, CancellationToken token) =>
        _statements.PruneAsync(db, tenant, now, token);
}
