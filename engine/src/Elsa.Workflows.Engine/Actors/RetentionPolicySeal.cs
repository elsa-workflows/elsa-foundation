using System.Security.Cryptography;
using System.Text;
using Elsa.Actors.Core;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// Writes and reads one tenant's stored retention policy. The row carries a keyed hash, so that a change which did not come through here deletes
/// nothing.
/// </summary>
internal sealed class RetentionPolicySeal(string tenant, string type, byte[] issuerKey)
{
    private static readonly ActorRetentionPolicy KeepEverything = new(0, new());

    internal StoredRetentionPolicy Close(ActorRetentionPolicy policy)
    {
        var (finished, cancelled, faulted) = policy.Windows;
        var row = new StoredRetentionPolicy(type, policy.Revision, finished?.Ticks, cancelled?.Ticks, faulted?.Ticks, []);
        return row with { Authentication = Authenticate(row) };
    }

    internal ActorRetentionPolicy Open(StoredRetentionPolicy? row)
    {
        if (row is null) return KeepEverything;
        if (row.ActorType != type || !CryptographicOperations.FixedTimeEquals(row.Authentication, Authenticate(row)))
            throw new StoreFormatException("The tenant retention policy is invalid or unauthenticated.");
        return new(row.Revision, new(Window(row.FinishedTicks), Window(row.CancelledTicks), Window(row.FaultedTicks)));

        static TimeSpan? Window(long? ticks) => ticks is { } finite ? TimeSpan.FromTicks(finite) : null;
    }

    private byte[] Authenticate(StoredRetentionPolicy row) => HMACSHA256.HashData(issuerKey, Encoding.UTF8.GetBytes(DurableKeyJson.Write(new
    {
        Domain = "elsa-preview/retention-policy/1", Tenant = tenant, Type = row.ActorType, row.Revision, row.FinishedTicks, row.CancelledTicks, row.FaultedTicks
    })));
}
