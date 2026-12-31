using System.Text.Json;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretLifecycleTests : IDisposable
{
    private const string TenantId = "tenant-1";
    private readonly FakeTimeProvider _clock = new();
    private readonly ServiceProvider _provider;
    private readonly ISecretOperations _operations;
    private readonly ISecretValueResolver _resolver;
    private readonly ISecretRecordStore _recordStore;

    public SecretLifecycleTests()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Elsa:Secrets:EncryptionKey"] = "tests-only-secret-key",
                ["External:ApiKey"] = "from-configuration"
            })
            .Build();
        _provider = new ServiceCollection()
            .AddSingleton<TimeProvider>(_clock)
            .AddSingleton<IConfiguration>(configuration)
            .AddSecrets(configuration)
            .AddSingleton<ISecretTypeProvider, ConfigurationOnlyType>()
            .BuildServiceProvider();
        _operations = ActivatorUtilities.CreateInstance<DefaultSecretOperations>(_provider);
        _resolver = _provider.GetRequiredService<ISecretValueResolver>();
        _recordStore = _provider.GetRequiredService<ISecretRecordStore>();
    }

    [Fact]
    public async Task Creation_preserves_the_name_and_keeps_the_value_out_of_the_list()
    {
        var created = await CreateEncryptedAsync(" Payments.Api ");

        Assert.Equal("Payments.Api", created.Name);
        Assert.Equal("Payments.Api", created.DisplayName);
        Assert.Null(created.ExpiresAt);

        var listed = Assert.Single((await _operations.ListAsync(TenantId, new SecretQuery())).Items);
        Assert.Equal("Payments.Api", listed.Name);
        Assert.DoesNotContain("secret-value", JsonSerializer.Serialize(listed), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Looking_up_a_name_with_different_casing_preserves_its_original_spelling()
    {
        await CreateEncryptedAsync(" DbConnectionString ");
        await Assert.ThrowsAsync<SecretNameInUseException>(async () =>
            await CreateEncryptedAsync(" DBCONNECTIONSTRING "));

        Assert.Equal("DbConnectionString", (await _operations.FindAsync(TenantId, "dbconnectionstring"))!.Name);
        var updated = await _operations.UpdateAsync(TenantId, "DBCONNECTIONSTRING", "Database");
        Assert.Equal("DbConnectionString", updated.Name);
        var rotated = await _operations.RotateAsync(TenantId, "dbConnectionString", new RotateSecretRequest { Value = "rotated" });
        Assert.Equal("DbConnectionString", rotated.Name);
        var resolved = await _resolver.ResolveAsync(TenantId, new SecretReference("DBCONNECTIONSTRING"));
        Assert.True(resolved.Succeeded);
        Assert.Equal("rotated", resolved.Value);
        Assert.Equal("DbConnectionString", resolved.Metadata!.Name);
        Assert.True((await _operations.TestAsync(TenantId, "dbconnectionstring")).Succeeded);
        Assert.Equal("DbConnectionString", (await _operations.RevokeAsync(TenantId, "DBCONNECTIONSTRING"))!.Name);
        Assert.True(await _operations.DeleteAsync(TenantId, "dbconnectionstring"));
        Assert.Equal("DBConnectionString", (await CreateEncryptedAsync("DBConnectionString")).Name);
    }

    [Fact]
    public async Task Resolution_returns_the_value_from_the_encrypted_store()
    {
        await CreateEncryptedAsync("payments.api", value: "secret-value");

        var resolved = await _resolver.ResolveAsync(TenantId, new SecretReference("payments.api", SecretTypeNames.Text));

        Assert.True(resolved.Succeeded);
        Assert.Equal("secret-value", resolved.Value);
        Assert.Equal("payments.api", resolved.Metadata!.Name);
    }

    [Fact]
    public async Task Rotation_retires_the_previous_version_and_returns_the_new_value_on_resolution()
    {
        await CreateEncryptedAsync("payments.api", value: "old-value");

        var rotated = await _operations.RotateAsync(TenantId, "payments.api", new RotateSecretRequest { Value = "new-value" });
        var resolved = await _resolver.ResolveAsync(TenantId, new SecretReference("payments.api"));

        Assert.Equal(2, rotated.CurrentVersion);
        Assert.Equal("new-value", resolved.Value);
        var stored = await _recordStore.FindAsync(TenantId, "payments.api");
        Assert.NotNull(stored);
        Assert.Equal(SecretStatus.Retired, Assert.Single(stored.Versions, version => version.Version == 1).Status);
        Assert.Equal(SecretStatus.Active, Assert.Single(stored.Versions, version => version.Version == 2).Status);
    }

    [Fact]
    public async Task Revocation_prevents_runtime_resolution()
    {
        await CreateEncryptedAsync("payments.api");

        var revoked = await _operations.RevokeAsync(TenantId, "payments.api");
        var resolved = await _resolver.ResolveAsync(TenantId, new SecretReference("payments.api"));

        Assert.NotNull(revoked);
        Assert.Equal(SecretStatus.Revoked, (await _operations.FindAsync(TenantId, "payments.api"))!.Status);
        Assert.Equal(SecretStatus.Revoked, Assert.Single((await _operations.ListAsync(TenantId, new SecretQuery(Status: SecretStatus.Revoked))).Items).Status);
        Assert.False(resolved.Succeeded);
        Assert.Equal(SecretResolutionFailureCode.Revoked, resolved.FailureCode);
    }

    [Fact]
    public async Task Rotating_a_revoked_secret_makes_it_resolvable_with_the_new_value()
    {
        await CreateEncryptedAsync("payments.api");
        await _operations.RevokeAsync(TenantId, "payments.api");

        await _operations.RotateAsync(TenantId, "payments.api", new RotateSecretRequest { Value = "new-value" });

        var resolved = await _resolver.ResolveAsync(TenantId, new SecretReference("payments.api"));
        Assert.Equal("new-value", resolved.Value);
        var stored = await _recordStore.FindAsync(TenantId, "payments.api");
        Assert.NotNull(stored);
        Assert.Equal(SecretStatus.Revoked, Assert.Single(stored.Versions, version => version.Version == 1).Status);
    }

    [Fact]
    public async Task Deleted_secrets_are_hidden_even_when_listing_deleted_records()
    {
        await CreateEncryptedAsync("payments.api");

        Assert.True(await _operations.DeleteAsync(TenantId, "payments.api"));
        Assert.Empty((await _operations.ListAsync(TenantId, new SecretQuery())).Items);
        Assert.Empty((await _operations.ListAsync(TenantId, new SecretQuery(Status: SecretStatus.Deleted))).Items);
        Assert.Null(await _operations.FindAsync(TenantId, "payments.api"));
        Assert.False(await _operations.DeleteAsync(TenantId, "payments.api"));
        Assert.Equal("not-found", (await _operations.TestAsync(TenantId, "payments.api")).Code);

        var resolved = await _resolver.ResolveAsync(TenantId, new SecretReference("payments.api"));

        Assert.Equal(SecretResolutionFailureCode.NotFound, resolved.FailureCode);
    }

    [Fact]
    public async Task Updating_a_deleted_secret_reports_it_as_missing()
    {
        await CreateEncryptedAsync("payments.api");
        await _operations.DeleteAsync(TenantId, "payments.api");

        await Assert.ThrowsAsync<SecretNotFoundException>(async () =>
            await _operations.UpdateAsync(TenantId, "payments.api", "Updated"));

        var tombstone = (await _recordStore.FindAsync(TenantId, "payments.api"))!;

        Assert.Equal(SecretStatus.Deleted, tombstone.Status);
        Assert.NotEqual("Updated", tombstone.DisplayName);
        Assert.Null(await _operations.FindAsync(TenantId, "payments.api"));
    }

    [Fact]
    public async Task Rotating_a_deleted_secret_reports_it_as_missing()
    {
        await CreateEncryptedAsync("payments.api");
        await _operations.DeleteAsync(TenantId, "payments.api");

        await Assert.ThrowsAsync<SecretNotFoundException>(async () =>
            await _operations.RotateAsync(TenantId, "payments.api", new RotateSecretRequest { Value = "new-value" }));

        var tombstone = (await _recordStore.FindAsync(TenantId, "payments.api"))!;

        Assert.Equal(SecretStatus.Deleted, tombstone.Status);
        Assert.Single(tombstone.Versions);
        Assert.Null(await _operations.FindAsync(TenantId, "payments.api"));
    }

    [Fact]
    public async Task Reusing_a_name_creates_an_independent_secret_and_preserves_deleted_history()
    {
        var original = await CreateEncryptedAsync("payments.api", value: "first-value");
        await _operations.RotateAsync(TenantId, "payments.api", new RotateSecretRequest { Value = "second-value" });
        Assert.True(await _operations.DeleteAsync(TenantId, "payments.api"));

        var recreated = await CreateEncryptedAsync("payments.api", value: "third-value");

        Assert.NotEqual(original.Id, recreated.Id);
        Assert.Equal(1, recreated.CurrentVersion);
        Assert.Equal(recreated.Id, (await _operations.FindAsync(TenantId, "payments.api"))!.Id);
        Assert.Equal("third-value", (await _resolver.ResolveAsync(TenantId, new SecretReference("payments.api"))).Value);
        // Nothing of the deleted secret shows through: the new one rotates on from its own first version.
        Assert.Equal(2, (await _operations.RotateAsync(TenantId, "payments.api", new RotateSecretRequest { Value = "fourth-value" })).CurrentVersion);
        Assert.Single((await _operations.ListAsync(TenantId, new SecretQuery())).Items);

        var deleted = Assert.Single((await _recordStore.ListPageAsync(
            TenantId,
            new SecretRecordStoreListRequest(status: SecretStatus.Deleted))).Items);
        Assert.Equal(original.Id, deleted.Id);
        Assert.Equal([1, 2], deleted.Versions.Select(version => version.Version));

        Assert.True(await _operations.DeleteAsync(TenantId, "payments.api"));
        Assert.Null(await _operations.FindAsync(TenantId, "payments.api"));
        Assert.Equal(2, (await _recordStore.ListPageAsync(
            TenantId,
            new SecretRecordStoreListRequest(status: SecretStatus.Deleted))).TotalCount);
    }

    /// <summary>
    /// A store keys a deleted secret by its tenant id, name and id, so creation refuses a name that leaves that key no
    /// room within <see cref="SecretNameConstraints.MaximumKeyLength"/>, whatever the store, and says how long a name the
    /// tenant can have. One at the limit is created and deleted.
    /// </summary>
    [Fact]
    public async Task Creation_reserves_room_for_the_deletion_key()
    {
        var tenantId = SecretKeyLimit.TenantId;
        var limit = SecretKeyLimit.NameLength;
        var atLimit = await CreateEncryptedAsync(new string('a', limit), tenantId: tenantId);
        Assert.Equal(SecretKeyLimit.SecretIdLength, atLimit.Id.Length);
        SecretKeyLimit.AssertFillsKey(atLimit.Name, atLimit.Id);
        Assert.True(await _operations.DeleteAsync(tenantId, atLimit.Name));

        var refused = await Assert.ThrowsAsync<InvalidSecretException>(async () =>
            await CreateEncryptedAsync(new string('b', limit + 1), tenantId: tenantId));

        Assert.Contains($"Secret name cannot exceed {limit} characters in this tenant", refused.Message, StringComparison.Ordinal);
        Assert.Null(await _recordStore.FindAsync(tenantId, new string('b', limit + 1)));
    }

    [Fact]
    public async Task A_revoked_secret_still_reserves_its_name()
    {
        var original = await CreateEncryptedAsync("payments.api", value: "first-value");
        await _operations.RevokeAsync(TenantId, "payments.api");

        var refused = await Assert.ThrowsAsync<SecretNameInUseException>(async () =>
            await CreateEncryptedAsync("payments.api", value: "replacement-value"));

        Assert.Equal("A secret with the same name already exists.", refused.Message);
        Assert.Equal("payments.api", refused.SecretName);
        var holder = (await _operations.FindAsync(TenantId, "payments.api"))!;
        Assert.Equal(original.Id, holder.Id);
        Assert.Equal(SecretStatus.Revoked, holder.Status);
    }

    [Fact]
    public async Task The_configuration_store_reads_the_value_from_host_configuration()
    {
        await _operations.CreateAsync(TenantId, new CreateSecretRequest
        {
            Name = "external.api-key",
            StoreName = SecretStoreNames.Configuration,
            TypeName = SecretTypeNames.Text,
            ConfigurationKey = "External:ApiKey"
        });

        var resolved = await _resolver.ResolveAsync(TenantId, new SecretReference("external.api-key"));

        Assert.True(resolved.Succeeded);
        Assert.Equal("from-configuration", resolved.Value);
    }

    [Fact]
    public async Task Resolving_a_deleted_secret_hides_its_type_and_scope()
    {
        await _operations.CreateAsync(TenantId, new CreateSecretRequest
        {
            Name = "payments.api",
            TypeName = SecretTypeNames.Text,
            StoreName = SecretStoreNames.Encrypted,
            Scope = "payments",
            Value = "secret-value"
        });

        await _operations.DeleteAsync(TenantId, "payments.api");

        var resolved = await _resolver.ResolveAsync(TenantId, new SecretReference("payments.api", SecretTypeNames.RsaKey, "other"));

        Assert.False(resolved.Succeeded);
        Assert.Equal(SecretResolutionFailureCode.NotFound, resolved.FailureCode);
    }

    [Fact]
    public async Task A_secret_without_an_active_version_resolves_as_inactive()
    {
        await _recordStore.TryAddAsync(new Secret
        {
            Id = SecretTestIds.Next(),
            TenantId = TenantId,
            Name = "empty.secret",
            DisplayName = "empty.secret",
            TypeName = SecretTypeNames.Text,
            StoreName = SecretStoreNames.Encrypted
        });

        var resolved = await _resolver.ResolveAsync(TenantId, new SecretReference("empty.secret"));

        Assert.False(resolved.Succeeded);
        Assert.Equal(SecretResolutionFailureCode.Inactive, resolved.FailureCode);
    }

    [Fact]
    public async Task An_expired_latest_version_prevents_fallback_to_an_older_value()
    {
        await _recordStore.TryAddAsync(new Secret
        {
            Id = SecretTestIds.Next(),
            TenantId = TenantId,
            Name = "expiring.secret",
            DisplayName = "expiring.secret",
            TypeName = SecretTypeNames.Text,
            StoreName = SecretStoreNames.Encrypted,
            Versions =
            [
                new SecretVersion
                {
                    Version = 1,
                    Payload = SecretPayload.FromValue("old-value")
                },
                new SecretVersion
                {
                    Version = 2,
                    ExpiresAt = _clock.GetUtcNow().AddMinutes(-1),
                    Payload = SecretPayload.FromValue("expired-new-value")
                }
            ]
        });

        var resolved = await _resolver.ResolveAsync(TenantId, new SecretReference("expiring.secret"));

        Assert.False(resolved.Succeeded);
        Assert.Equal(SecretResolutionFailureCode.Expired, resolved.FailureCode);
    }

    [Fact]
    public async Task Every_lifecycle_operation_remains_tenant_isolated()
    {
        await CreateEncryptedAsync("shared.name", "alpha-value", "tenant-alpha");
        await CreateEncryptedAsync("shared.name", "beta-value", "tenant-beta");

        await _operations.UpdateAsync("tenant-alpha", "shared.name", "Alpha");
        await _operations.RotateAsync("tenant-alpha", "shared.name", new RotateSecretRequest { Value = "alpha-rotated" });
        await _operations.RevokeAsync("tenant-beta", "shared.name");

        Assert.Equal("Alpha", (await _operations.FindAsync("tenant-alpha", "shared.name"))!.DisplayName);
        Assert.Equal(SecretStatus.Revoked, (await _operations.FindAsync("tenant-beta", "shared.name"))!.Status);
        Assert.Equal("alpha-rotated", (await _resolver.ResolveAsync("tenant-alpha", new SecretReference("shared.name"))).Value);
        Assert.Equal(SecretResolutionFailureCode.Revoked, (await _resolver.ResolveAsync("tenant-beta", new SecretReference("shared.name"))).FailureCode);
        Assert.True((await _operations.TestAsync("tenant-alpha", "shared.name")).Succeeded);
        Assert.Equal("inactive", (await _operations.TestAsync("tenant-beta", "shared.name")).Code);
        Assert.Single((await _operations.ListAsync("tenant-alpha", new SecretQuery())).Items);
        Assert.Single((await _operations.ListAsync("tenant-beta", new SecretQuery())).Items);

        Assert.True(await _operations.DeleteAsync("tenant-alpha", "shared.name"));
        Assert.Null(await _operations.FindAsync("tenant-alpha", "shared.name"));
        Assert.Equal(SecretStatus.Revoked, (await _operations.FindAsync("tenant-beta", "shared.name"))!.Status);
    }

    [Theory]
    [InlineData("missing-store", SecretTypeNames.Text, "Secret store not found.")]
    [InlineData(SecretStoreNames.Encrypted, "missing-type", "Secret type not found.")]
    [InlineData(SecretStoreNames.Encrypted, ConfigurationOnlyType.Name, "Secret type is not compatible with the selected store.")]
    public async Task Creation_reports_unavailable_or_incompatible_stores_and_types_as_configuration_errors(string storeName, string typeName, string message)
    {
        var refused = await Assert.ThrowsAsync<SecretStoreConfigurationException>(() => _operations.CreateAsync(TenantId, new CreateSecretRequest
        {
            Name = "payments.api",
            TypeName = typeName,
            StoreName = storeName,
            Value = "secret-value"
        }));

        Assert.Equal(message, refused.Message);
        Assert.IsAssignableFrom<InvalidOperationException>(refused);
        Assert.Null(await _operations.FindAsync(TenantId, "payments.api"));
    }

    private sealed class ConfigurationOnlyType() : DelegatingSecretTypeProvider(new(
        Name, "Configuration-only text", "A type no encrypted store can hold.", "text", [SecretStoreNames.Configuration]))
    {
        public const string Name = "configuration-only-text";
    }

    private Task<SecretMetadata> CreateEncryptedAsync(
        string name,
        string value = "secret-value",
        string tenantId = TenantId) =>
        _operations.CreateAsync(tenantId, new CreateSecretRequest
        {
            Name = name,
            TypeName = SecretTypeNames.Text,
            StoreName = SecretStoreNames.Encrypted,
            Value = value
        });

    public void Dispose() => _provider.Dispose();
}
