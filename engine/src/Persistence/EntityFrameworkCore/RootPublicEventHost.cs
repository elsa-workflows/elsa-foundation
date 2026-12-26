using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed record RootPublicEventHost(string ActorType)
{
    internal string? AuthoredStandaloneTenant { get; init; }

    internal bool MatchesEventAuthority(RootPublicEventHost host) => ActorType == host.ActorType;

    internal static void RequireConfiguredActorType(string actorType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorType);
        if (!FoundationMetadataLimits.FitsName(actorType) || actorType.Contains('\0'))
            throw new ArgumentException("Invalid public Event host actor type.", nameof(actorType));
    }

    internal static async Task InstallAsync(EngineDb db, RootPublicEventHost? expected, bool create, CancellationToken token)
    {
        if (create)
        {
            if (expected is null)
                throw new StoreFormatException("Set the Event host actor type when installing a new shipped store.");
            await using var engine = EngineDialect.For(db).Open(db);
            engine.Add(new PublicEventHostEntity { Singleton = true, ActorType = expected.ActorType });
            await engine.SaveChangesAsync(token);
        }
        await ReadAsync(db, token);
    }

    internal static async Task RequireAsync(EngineDb db, RootPublicEventHost expected,
        CancellationToken token)
    {
        if (!expected.MatchesEventAuthority(await ReadAsync(db, token)))
            throw new StoreFormatException("The public Event host authority differs from the configured actor type.");
    }

    internal static async Task<RootPublicEventHost> ReadAsync(EngineDb db, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var installed = await engine.Set<PublicEventHostEntity>().Where(row => row.Singleton).Select(row => new RootPublicEventHost(row.ActorType))
            .SingleOrDefaultAsync(token) ?? throw new StoreFormatException("The store has no public Event host authority.");
        if (db.PublicEventHost is { } expected && !expected.MatchesEventAuthority(installed))
            throw new StoreFormatException("The public Event host authority differs from the configured actor type.");
        return installed;
    }
}
