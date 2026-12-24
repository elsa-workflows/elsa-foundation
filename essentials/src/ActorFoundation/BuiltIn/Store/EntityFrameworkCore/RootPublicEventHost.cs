using Kernel.Durable;

namespace Kernel.EntityFramework;

internal sealed record RootPublicEventHost(string ActorType, bool ProtectsStarts)
{
    internal string? AuthoredStandaloneTenant { get; init; }

    internal bool MatchesEventAuthority(RootPublicEventHost? host) =>
        host is not null && ActorType == host.ActorType && ProtectsStarts == host.ProtectsStarts;

    internal static void RequireConfiguredActorType(string actorType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorType);
        if (!FoundationMetadataLimits.FitsName(actorType) || actorType.Contains('\0'))
            throw new ArgumentException("Invalid public Event host actor type.", nameof(actorType));
    }

    internal static async Task InstallAsync(KernelDb db, RootPublicEventHost? expected, bool create, CancellationToken token)
    {
        if (create)
        {
            if (expected is null)
                throw new StoreFormatException("Set the Event host actor type and root start protection when installing a new shipped store.");
            await EventDispatchStatements.For(db).InsertHostAsync(db, expected, token);
        }
        await ReadAsync(db, token);
    }

    internal static async Task RequireAsync(KernelDb db, RootPublicEventHost expected,
        CancellationToken token)
    {
        if (!expected.MatchesEventAuthority(await ReadAsync(db, token)))
            throw new StoreFormatException("The public Event host authority differs from the configured actor type or root start protection.");
    }

    internal static async Task<RootPublicEventHost> ReadAsync(KernelDb db, CancellationToken token)
    {
        var installed = await EventDispatchStatements.For(db).ReadHostAsync(db, token)
            ?? throw new StoreFormatException("The store has no public Event host authority.");
        if (db.PublicEventHost is { } expected && !expected.MatchesEventAuthority(installed))
            throw new StoreFormatException("The public Event host authority differs from the configured actor type or root start protection.");
        return installed;
    }
}
