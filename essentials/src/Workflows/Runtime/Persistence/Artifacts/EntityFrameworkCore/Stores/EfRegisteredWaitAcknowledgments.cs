using System.Buffers.Binary;
using System.Security.Cryptography;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.EntityFramework;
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
        if (await context.RegisteredWaitAcknowledgments.AnyAsync(row => row.Id == id, token)) return;
        var entity = new RegisteredWaitAcknowledgmentEntity { Id = id, Tenant = tenant, RunReference = runId };
        context.RegisteredWaitAcknowledgments.Add(entity);
        try
        {
            await context.SaveChangesAsync(token);
        }
        catch (Exception error) when (EfRelationalExceptionClassifier.IsSaveConflict(error, EfWriteConflict.UniqueKey))
        {
            // A concurrent acknowledgement committed the same exact receipt.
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
            .Select(row => row.Id).ToArrayAsync(token);
        return found.Select(id => byIdentity[id]).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<RegisteredWaitAcknowledgmentMarker>> ReadPageAsync(string tenant, string after,
        int count, CancellationToken token)
    {
        access.Current.EnsureTenantScope(tenant);
        return await context.RegisteredWaitAcknowledgments.AsNoTracking()
            .Where(row => row.Tenant == tenant && string.Compare(row.Id, after) > 0).OrderBy(row => row.Id).Take(count)
            .Select(row => new RegisteredWaitAcknowledgmentMarker(row.Id, row.RunReference)).ToArrayAsync(token);
    }

    public async Task RemoveRetiredMarkersAsync(string tenant, string runId, IReadOnlyList<string> ids, CancellationToken token)
    {
        access.Current.EnsureTenantScope(tenant);
        await context.RegisteredWaitAcknowledgments.Where(row => row.Tenant == tenant && row.RunReference == runId && ids.Contains(row.Id))
            .ExecuteDeleteAsync(token);
    }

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
