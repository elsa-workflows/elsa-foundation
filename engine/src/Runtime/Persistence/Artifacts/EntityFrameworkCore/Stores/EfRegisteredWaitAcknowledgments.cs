using System.Buffers.Binary;
using System.Security.Cryptography;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

internal sealed class EfRegisteredWaitAcknowledgments(RuntimeDbContext context, IPersistenceAccessContextAccessor access)
    : IRegisteredWaitAcknowledgments
{
    public async Task AcknowledgeAsync(string tenant, string runId, string waitId, string eventId, CancellationToken token)
    {
        access.Current.EnsureTenantScope(tenant);
        var id = Identity(tenant, runId, waitId, eventId);
        if (await HasReadableAcknowledgmentAsync(id, token)) return;
        var entity = new RegisteredWaitAcknowledgmentEntity { Id = id, Tenant = tenant, RunReference = runId, SchemaVersion = WriteVersion() };
        context.RegisteredWaitAcknowledgments.Add(entity);
        try
        {
            await context.SaveChangesAsync(token);
        }
        catch (Exception error) when (EfRelationalExceptionClassifier.IsSaveConflict(error, EfWriteConflict.UniqueKey))
        {
            // A concurrent acknowledgement is sufficient only if its exact committed marker is readable.
            context.Entry(entity).State = EntityState.Detached;
            if (!await HasReadableAcknowledgmentAsync(id, token)) throw;
        }
        finally
        {
            context.Entry(entity).State = EntityState.Detached;
        }
    }

    public async Task<IReadOnlySet<string>> FindAcknowledgedAsync(string tenant, string runId,
        IReadOnlyDictionary<string, string> receipts, CancellationToken token)
    {
        access.Current.EnsureTenantScope(tenant);
        var byIdentity = receipts.ToDictionary(receipt => Identity(tenant, runId, receipt.Key, receipt.Value),
            receipt => receipt.Key, StringComparer.Ordinal);
        var identities = byIdentity.Keys.ToArray();
        var found = await context.RegisteredWaitAcknowledgments.AsNoTracking().Where(row => identities.Contains(row.Id))
            .Select(row => new { row.Id, row.SchemaVersion }).ToArrayAsync(token);
        foreach (var row in found) EnsureReadable(row.SchemaVersion);
        return found.Select(row => byIdentity[row.Id]).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<RegisteredWaitAcknowledgmentMarker>> ReadPageAsync(string tenant, string after,
        int count, CancellationToken token)
    {
        access.Current.EnsureTenantScope(tenant);
        var rows = await context.RegisteredWaitAcknowledgments.AsNoTracking()
            .Where(row => row.Tenant == tenant && string.Compare(row.Id, after) > 0).OrderBy(row => row.Id).Take(count)
            .Select(row => new { row.Id, row.RunReference, row.SchemaVersion }).ToArrayAsync(token);
        foreach (var row in rows) EnsureReadable(row.SchemaVersion);
        return rows.Select(row => new RegisteredWaitAcknowledgmentMarker(row.Id, row.RunReference)).ToArray();
    }

    public async Task RemoveRetiredMarkersAsync(string tenant, string runId, IReadOnlyList<string> ids, CancellationToken token)
    {
        access.Current.EnsureTenantScope(tenant);
        var version = WriteVersion();
        await context.RegisteredWaitAcknowledgments.Where(row => row.Tenant == tenant && row.RunReference == runId &&
                row.SchemaVersion == version && ids.Contains(row.Id))
            .ExecuteDeleteAsync(token);
    }

    private async Task<bool> HasReadableAcknowledgmentAsync(string id, CancellationToken token)
    {
        var version = await context.RegisteredWaitAcknowledgments.Where(row => row.Id == id)
            .Select(row => row.SchemaVersion).SingleOrDefaultAsync(token);
        if (version is null) return false;
        EnsureReadable(version);
        return true;
    }

    private static void EnsureReadable(string version) => EfSchemaVersion.EnsureReadable(RuntimeRegisteredWaitAcknowledgmentEfModule.Chain, version);

    private string WriteVersion() => RuntimeSchemaWriteVersion.For(context, RuntimeRegisteredWaitAcknowledgmentEfModule.SchemaFamily,
        RuntimeRegisteredWaitAcknowledgmentEfModule.SchemaVersion);

    internal static string Identity(params string[] values)
    {
        // Preserve the ordinal identity of each UTF-16 code unit, including an unpaired surrogate.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[sizeof(int)];
        foreach (var value in values)
        {
            BinaryPrimitives.WriteInt32LittleEndian(length, value.Length);
            hash.AppendData(length);
            var bytes = new byte[checked(value.Length * sizeof(char))];
            for (var index = 0; index < value.Length; index++)
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(index * sizeof(char)), value[index]);
            hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
