using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Adds the events that workflows of one tenant publish to what the host hands on to another system. <see cref="EventOutbox"/> takes them from there.
/// </summary>
internal static class RootAuthoredStandaloneEvents
{
    internal static async Task InstallAsync(EngineDb db, bool create, CancellationToken token)
    {
        if (create)
        {
            await using var engine = db.Open();
            engine.Add(new AuthoredEventHostEntity { Singleton = true, Tenant = db.PublicEventHost?.AuthoredStandaloneTenant });
            await engine.SaveChangesAsync(token);
        }
        await ReadTenantAsync(db, token);
    }

    /// <summary>The tenant whose events are handed on, or null when none are. It stays so until the transaction ends.</summary>
    internal static async Task<string?> ReadTenantAsync(EngineDb db, CancellationToken token)
    {
        var dialect = db;
        await using var engine = dialect.Open();
        var selected = await dialect.HoldShared<AuthoredEventHostEntity>(engine, "\"Singleton\" = {0}", true).AsNoTracking().SingleOrDefaultAsync(token);
        if (selected is null || selected.Tenant is { } tenant && !IsOrdinaryTenant(tenant) || selected.Tenant != db.PublicEventHost?.AuthoredStandaloneTenant)
            throw new StoreFormatException("The selected authored standalone Event publisher scope does not belong to the installed store.");
        return selected.Tenant;
    }

    private static bool IsOrdinaryTenant(string tenant) => tenant.Length is >= 1 and <= 64 &&
        tenant.All(value => value is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    /// <summary>Adds an event that <paramref name="reference"/> published, for the host to hand on. The caller saves it.</summary>
    internal static void Capture(EngineDbContext engine, string tenant, string reference, int partition, PublicationInfo ticket)
    {
        var name = ticket.QualifiedKey[(tenant.Length + 1)..];
        var committed = ticket.Author!.AcceptedAt!.Value;
        var (payload, escaped) = ticket.Payload;
        engine.Add(new AuthoredEventTransferEntity
        {
            Occurrence = ticket.Occurrence, Publisher = reference, Partition = partition, EventName = name, Payload = payload,
            PayloadEscaped = escaped, CommittedAt = committed,
            Fingerprint = OutgoingEvent.FingerprintFor(tenant, ticket.Occurrence, reference, partition, name,
                ticket.Payload, committed)
        });
    }
}
