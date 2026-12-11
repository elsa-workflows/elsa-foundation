using Kernel.Durable;

namespace Kernel.EntityFramework;

internal sealed record RootPublicEventHost(string ActorType, bool ProtectsStarts)
{
    internal const string Table = "FoundationPublicEventHost";
    internal string? AuthoredStandaloneTenant { get; init; }

    internal bool MatchesEventAuthority(RootPublicEventHost? host) =>
        host is not null && ActorType == host.ActorType && ProtectsStarts == host.ProtectsStarts;

    internal static void RequireConfiguredActorType(string actorType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorType);
        if (!FoundationMetadataLimits.FitsName(actorType) || actorType.Contains('\0'))
            throw new ArgumentException("Invalid public Event host actor type.", nameof(actorType));
    }

    internal static string Columns(bool sqlite) => sqlite
        ? """
          "Singleton" INTEGER PRIMARY KEY CHECK ("Singleton" = 1),
          "ActorType" TEXT COLLATE BINARY NOT NULL,
          "ProtectsStarts" INTEGER NOT NULL CHECK ("ProtectsStarts" IN (0, 1)),
          FOREIGN KEY ("Singleton") REFERENCES "FoundationRootIssuer" ("Singleton")
          """
        : """
          "Singleton" boolean PRIMARY KEY CHECK ("Singleton"),
          "ActorType" text COLLATE "C" NOT NULL,
          "ProtectsStarts" boolean NOT NULL,
          FOREIGN KEY ("Singleton") REFERENCES "FoundationRootIssuer" ("Singleton")
          """;

    internal static async Task InstallAsync(KernelDb db, RootPublicEventHost? expected, bool create, CancellationToken token)
    {
        if (create)
        {
            if (expected is null)
                throw new StoreFormatException("Set the Event host actor type and root start protection when installing a new shipped store.");
            await EventDispatchStatements.For(db).InsertHostAsync(db, expected, token);
        }
        await ReadAsync(db, bind: null, token);
    }

    internal static async Task RequireAsync(KernelDb db, RootPublicEventHost expected, Func<FormattableString, FormattableString>? bind,
        CancellationToken token)
    {
        if (db.UsesRootPublicEventHost && !expected.MatchesEventAuthority(await ReadAsync(db, bind, token)))
            throw new StoreFormatException("The public Event host authority differs from the configured actor type or root start protection.");
    }

    internal static async Task<RootPublicEventHost?> ReadAsync(KernelDb db, Func<FormattableString, FormattableString>? bind,
        CancellationToken token)
    {
        if (!db.UsesRootPublicEventHost) return null;
        var row = await EventDispatchStatements.For(db).ReadHostAsync(db, bind, token);
        if (!row.SourceReady || row.ActorType is null || row.ProtectsStarts is null)
            throw new StoreFormatException("The installed public Event host authority is unavailable.");
        var installed = new RootPublicEventHost(row.ActorType, row.ProtectsStarts.Value);
        if (db.PublicEventHost is { } expected && !expected.MatchesEventAuthority(installed))
            throw new StoreFormatException("The public Event host authority differs from the configured actor type or root start protection.");
        return installed;
    }
}
