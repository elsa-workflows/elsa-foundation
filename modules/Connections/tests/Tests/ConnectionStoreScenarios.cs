using Elsa.Connections.Core;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Core.Types;
using Xunit;

namespace Elsa.Connections.Tests;

internal static class ConnectionStoreScenarios
{
    internal static IReadOnlyList<(string OldIdentity, string NewIdentity)> IdentityChanges { get; } =
    [
        ("incarnation-a", "incarnation-b"),
        ("incarnation", "INCARNATION"),
        ("", "new-known-incarnation"),
        ("known", "")
    ];

    internal static ConnectionDocument NewDocument(string tenant, string name) => new()
    {
        Definition = new ConnectionDefinition
        {
            TenantId = tenant,
            Name = name,
            DisplayName = name,
            TypeName = ConnectionTypeNames.Http,
            AuthScheme = HttpAuthSchemes.Bearer
        },
        State = new ConnectionState { CreatedAt = DateTimeOffset.UnixEpoch }
    };

    internal static async Task VerifyReferenceExclusionAsync(IConnectionStore writer, IConnectionStore reader)
    {
        var tenant = $"references-{Guid.NewGuid():N}";
        var otherTenant = tenant.ToUpperInvariant();
        foreach (var (tenantId, name) in new[] { (tenant, "primary"), (tenant, "sibling"), (otherTenant, "sibling") })
        {
            var document = NewDocument(tenantId, name);
            document.Definition.SecretFields["token"] = new() { SecretName = "shared" };
            Assert.True(await writer.TryAddAsync(document));
        }

        Assert.True(await reader.IsSecretReferencedAsync(tenant, "SHARED", "PRIMARY"));
        Assert.False(await reader.IsSecretReferencedAsync(tenant, "unrelated", "PRIMARY"));

        Assert.True(await writer.DeleteAsync(tenant, "sibling"));
        Assert.False(await reader.IsSecretReferencedAsync(tenant, "shared", "PRIMARY"));
        Assert.True(await reader.IsSecretReferencedAsync(tenant, "shared"));
        Assert.True(await reader.IsSecretReferencedAsync(otherTenant, "shared"));
    }

    internal static async Task VerifyStaleSaveAsync(IConnectionStore writer, IConnectionStore contender, ConnectionDocument winner)
    {
        var tenant = winner.Definition.TenantId;
        var name = winner.Definition.Name;
        Assert.Equal("shared", winner.Definition.SecretFields["token"].SecretName);
        var expectedRevision = new ConnectionRevision(winner.Definition.IncarnationId, 1);
        var stale = await contender.FindAsync(tenant, name.ToUpperInvariant());
        Assert.NotNull(stale);

        winner.Definition.DisplayName = "Winner";
        winner.State.Status = ConnectionStatuses.Revoked;
        winner.Definition.SecretFields["token"] = new() { SecretName = "winner" };
        await writer.SaveAsync(winner);

        stale.Definition.DisplayName = "Loser";
        stale.Definition.SecretFields["token"] = new() { SecretName = "loser" };
        await Assert.ThrowsAsync<ConnectionConflictException>(() => contender.SaveAsync(stale).AsTask());

        var stored = await contender.FindAsync(tenant, name);
        Assert.NotNull(stored);
        Assert.Equal(expectedRevision, stored.GetRevision());
        Assert.Equal("Winner", stored.Definition.DisplayName);
        Assert.Equal(ConnectionStatuses.Revoked, stored.State.Status);
        Assert.True(await contender.IsSecretReferencedAsync(tenant, "winner"));
        Assert.Equal("winner", stored.Definition.SecretFields["token"].SecretName);
        Assert.False(await contender.IsSecretReferencedAsync(tenant, "shared"));
        Assert.False(await contender.IsSecretReferencedAsync(tenant, "loser"));
    }

    internal static async Task VerifyVersionedDeleteAsync(
        IConnectionStore writer, IConnectionStore reader, string tenant, string name, string expectedSecret, string expectedDisplayName)
    {
        Assert.False(await writer.TryDeleteAsync(tenant, name, new ConnectionRevision("", 0)));

        var retained = await reader.FindAsync(tenant, name);
        Assert.NotNull(retained);
        Assert.Equal(new ConnectionRevision("", 1), retained.GetRevision());
        Assert.Equal(expectedDisplayName, retained.Definition.DisplayName);
        Assert.True(await reader.IsSecretReferencedAsync(tenant, expectedSecret));
        Assert.Equal(expectedSecret, retained.Definition.SecretFields["token"].SecretName);

        Assert.True(await writer.TryDeleteAsync(tenant, name, retained.GetRevision()));
        Assert.Null(await reader.FindAsync(tenant, name));
        Assert.False(await reader.IsSecretReferencedAsync(tenant, expectedSecret));

        await Assert.ThrowsAsync<ConnectionConflictException>(() => reader.SaveAsync(retained).AsTask());
        Assert.Null(await writer.FindAsync(tenant, name));
        Assert.False(await writer.IsSecretReferencedAsync(tenant, expectedSecret));
    }

    internal static async Task VerifyDeleteAtVersionLimitAsync(IConnectionStore owner, IConnectionStore contender, string tenant)
    {
        var name = $"last-version-{Guid.NewGuid():N}";
        var secret = $"{name}-secret";
        var document = NewDocument(tenant, name);
        document.Definition.IncarnationId = "at-limit";
        document.Definition.SecretFields["token"] = new() { SecretName = secret };
        document.State.Version = int.MaxValue;
        Assert.True(await owner.TryAddAsync(document));

        Assert.False(await contender.TryDeleteAsync(tenant, name, new ConnectionRevision("AT-LIMIT", int.MaxValue)));
        var retained = await owner.FindAsync(tenant, name);
        Assert.NotNull(retained);
        Assert.Equal(new ConnectionRevision("at-limit", int.MaxValue), retained.GetRevision());
        Assert.Equal(secret, retained.Definition.SecretFields["token"].SecretName);
        Assert.True(await owner.IsSecretReferencedAsync(tenant, secret));

        Assert.True(await contender.TryDeleteAsync(tenant, name, retained.GetRevision()));
        Assert.Null(await owner.FindAsync(tenant, name));
        Assert.False(await owner.IsSecretReferencedAsync(tenant, secret));
    }

    internal static async Task VerifyReplacementAsync(
        IConnectionStore owner, IConnectionStore contender, string tenant, string oldIdentity, string newIdentity)
    {
        var name = $"recreated-{Guid.NewGuid():N}";
        var original = NewDocument(tenant, name);
        original.Definition.IncarnationId = oldIdentity;
        original.Definition.SecretFields["token"] = new() { SecretName = "stale-secret" };
        Assert.True(await owner.TryAddAsync(original));
        var stale = (await contender.FindAsync(tenant, name))!;
        var staleRevision = stale.GetRevision();
        Assert.Equal(new ConnectionRevision(oldIdentity, 0), staleRevision);

        Assert.True(await owner.DeleteAsync(tenant, name));
        var replacement = NewDocument(tenant, name);
        replacement.Definition.IncarnationId = newIdentity;
        replacement.Definition.DisplayName = "Replacement";
        replacement.Definition.SecretFields["token"] = new() { SecretName = "replacement-secret" };
        Assert.True(await owner.TryAddAsync(replacement));
        Assert.Equal(staleRevision.Version, replacement.State.Version);

        stale.Definition.DisplayName = "Stale overwrite";
        await Assert.ThrowsAsync<ConnectionConflictException>(() => contender.SaveAsync(stale).AsTask());
        Assert.False(await contender.TryDeleteAsync(tenant, name, staleRevision));

        var retained = (await owner.FindAsync(tenant, name))!;
        Assert.Equal(new ConnectionRevision(newIdentity, staleRevision.Version), retained.GetRevision());
        Assert.Equal("Replacement", retained.Definition.DisplayName);
        Assert.Equal("replacement-secret", retained.Definition.SecretFields["token"].SecretName);
        Assert.True(await contender.IsSecretReferencedAsync(tenant, "replacement-secret"));
        Assert.False(await contender.IsSecretReferencedAsync(tenant, "stale-secret"));

        retained.Definition.IncarnationId = "forged-incarnation";
        await Assert.ThrowsAsync<ConnectionConflictException>(() => contender.SaveAsync(retained).AsTask());

        var current = (await owner.FindAsync(tenant, name))!;
        Assert.Equal(replacement.GetRevision(), current.GetRevision());
        current.Definition.DisplayName = "Valid subsequent save";
        await contender.SaveAsync(current);
        var updated = (await owner.FindAsync(tenant, name))!;
        Assert.Equal(new ConnectionRevision(newIdentity, staleRevision.Version + 1), updated.GetRevision());
        Assert.Equal("Valid subsequent save", updated.Definition.DisplayName);
        Assert.True(await contender.TryDeleteAsync(tenant, name, updated.GetRevision()));
        Assert.False(await owner.IsSecretReferencedAsync(tenant, "replacement-secret"));
    }
}
