using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Persistence;
using Elsa.Secrets.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Secrets.Tests;

/// <summary>A rotation that fails halfway: the store refuses the new value, or another writer saves the secret first.</summary>
public sealed class SecretRotationFailureTests : IAsyncDisposable
{
    private const string Name = "payments.api";

    // Rotations of one secret wait for each other across the process, so a stuck one must not hold up the next test.
    private readonly string _tenantId = Guid.NewGuid().ToString("N");
    private readonly InMemorySecretRepository _secrets = new();
    private readonly GatedStore _store = new();
    private readonly ServiceProvider _provider;
    private readonly ISecretManager _manager;

    public SecretRotationFailureTests()
    {
        var configuration = new ConfigurationBuilder().Build();
        _provider = new ServiceCollection()
            .AddSingleton<ISecretRepository>(_secrets)
            .AddSingleton<ISecretStoreRegistry>(new SecretStoreRegistry([_store]))
            .AddSecrets(configuration)
            .BuildServiceProvider();
        _manager = _provider.GetRequiredService<ISecretManager>();
    }

    [Theory]
    [InlineData(SecretStatus.Active)]
    [InlineData(SecretStatus.Revoked)]
    public async Task A_Value_The_Store_Has_Not_Accepted_Never_Becomes_Current(SecretStatus status)
    {
        await CreateAsync();
        if (status == SecretStatus.Revoked)
            await ChangeAsync(secret => secret.Revoke());
        var store = new TaskCompletionSource<SecretPayload>();
        _store.Write = () => store.Task;

        var rotation = _manager.RotateAsync(_tenantId, Name, new RotateSecretRequest { Value = "new" }).AsTask();

        await AssertUnchangedAsync();
        store.SetException(new IOException("The store is unavailable."));
        await Assert.ThrowsAsync<IOException>(() => rotation);
        await AssertUnchangedAsync();

        async Task AssertUnchangedAsync()
        {
            var secret = (await _secrets.FindAsync(_tenantId, Name))!;
            Assert.Equal(status, secret.Status);
            Assert.Equal((1, status), (Assert.Single(secret.Versions).Version, secret.Versions[0].Status));
        }
    }

    [Fact]
    public async Task Losing_The_Save_Reports_A_Version_Conflict_When_The_Caller_Expected_A_Version()
    {
        await CreateAsync();
        ChangeSecretDuringWrite(secret => secret.Description = "Another writer");

        var conflict = await Assert.ThrowsAsync<SecretVersionConflictException>(async () =>
            await _manager.RotateAsync(_tenantId, Name, new RotateSecretRequest { Value = "new", ExpectedVersion = 1 }));

        Assert.Equal((Name, 1), (conflict.SecretName, conflict.CurrentVersion));
    }

    [Fact]
    public async Task Losing_The_Save_Is_No_Version_Conflict_When_The_Caller_Expected_None()
    {
        await CreateAsync();
        ChangeSecretDuringWrite(secret => secret.Description = "Another writer");

        var lost = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await _manager.RotateAsync(_tenantId, Name, new RotateSecretRequest { Value = "new" }));

        Assert.Equal("Secret changed concurrently.", lost.Message);
    }

    [Fact]
    public async Task A_Secret_Deleted_During_The_Write_Stays_Deleted()
    {
        await CreateAsync();
        ChangeSecretDuringWrite(secret => secret.Status = SecretStatus.Deleted);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await _manager.RotateAsync(_tenantId, Name, new RotateSecretRequest { Value = "new" }));

        Assert.Equal(SecretStatus.Deleted, (await _secrets.FindAsync(_tenantId, Name))!.Status);
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();

    private async Task CreateAsync() => await _manager.CreateAsync(_tenantId, new CreateSecretRequest
    {
        Name = Name,
        TypeName = SecretTypeNames.Text,
        StoreName = SecretStoreNames.Encrypted,
        Value = "old"
    });

    private void ChangeSecretDuringWrite(Action<Secret> change) => _store.Write = async () =>
    {
        await ChangeAsync(change);
        return SecretPayload.FromValue("new");
    };

    private async Task ChangeAsync(Action<Secret> change)
    {
        var loaded = (await _secrets.FindWithRevisionAsync(_tenantId, Name))!;
        change(loaded.Secret);
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await _secrets.SaveAsync(loaded.Secret, loaded.Revision)).Status);
    }

    /// <summary>Accepts every write at once until <see cref="Write"/> is set, and then does that instead.</summary>
    private sealed class GatedStore : ISecretStore
    {
        public Func<Task<SecretPayload>>? Write { get; set; }
        public SecretStoreDescriptor Descriptor { get; } = new(SecretStoreNames.Encrypted, "Gated", "", SecretStoreCapabilities.Write, false);

        public async ValueTask<SecretPayload> WriteAsync(SecretWriteContext context, CancellationToken cancellationToken = default) => Write is null ? context.Payload : await Write();
        public ValueTask<SecretPayload?> ReadAsync(SecretReadContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask DeleteAsync(SecretDeleteContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<SecretTestResult> TestAsync(SecretTestContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
