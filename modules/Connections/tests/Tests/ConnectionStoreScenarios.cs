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
