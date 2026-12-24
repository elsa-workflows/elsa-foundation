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
            .AddSingleton<ISecretRepository>(new RacedRepository(_secrets))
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
        var secret = (await _secrets.FindAsync(_tenantId, Name))!;
        if (status == SecretStatus.Revoked)
            secret.Revoke();
        _store.Write = new TaskCompletionSource<SecretPayload>();

        var rotation = _manager.RotateAsync(_tenantId, Name, new RotateSecretRequest { Value = "new" }).AsTask();

        AssertUnchanged();
        _store.Write.SetException(new IOException("The store is unavailable."));
        await Assert.ThrowsAsync<IOException>(() => rotation);
        AssertUnchanged();

        void AssertUnchanged()
        {
            Assert.Equal(status, secret.Status);
            Assert.Equal((1, status), (Assert.Single(secret.Versions).Version, secret.Versions[0].Status));
        }
    }

    [Fact]
    public async Task Losing_The_Save_Reports_A_Version_Conflict_When_The_Caller_Expected_A_Version()
    {
        await CreateAsync();

        var conflict = await Assert.ThrowsAsync<SecretVersionConflictException>(async () =>
            await _manager.RotateAsync(_tenantId, Name, new RotateSecretRequest { Value = "new", ExpectedVersion = 1 }));

        Assert.Equal((Name, 1), (conflict.SecretName, conflict.CurrentVersion));
    }

    [Fact]
    public async Task Losing_The_Save_Is_No_Version_Conflict_When_The_Caller_Expected_None()
    {
        await CreateAsync();

        var lost = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await _manager.RotateAsync(_tenantId, Name, new RotateSecretRequest { Value = "new" }));

        Assert.Equal("Secret changed concurrently.", lost.Message);
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();

    private async Task CreateAsync() => await _manager.CreateAsync(_tenantId, new CreateSecretRequest
    {
        Name = Name,
        TypeName = SecretTypeNames.Text,
        StoreName = SecretStoreNames.Encrypted,
        Value = "old"
    });

    /// <summary>Accepts every write at once until <see cref="Write"/> is set, and then waits for it.</summary>
    private sealed class GatedStore : ISecretStore
    {
        public TaskCompletionSource<SecretPayload>? Write { get; set; }
        public SecretStoreDescriptor Descriptor { get; } = new(SecretStoreNames.Encrypted, "Gated", "", SecretStoreCapabilities.Write, false);

        public async ValueTask<SecretPayload> WriteAsync(SecretWriteContext context, CancellationToken cancellationToken = default) => Write is null ? context.Payload : await Write.Task;
        public ValueTask<SecretPayload?> ReadAsync(SecretReadContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask DeleteAsync(SecretDeleteContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<SecretTestResult> TestAsync(SecretTestContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>Another writer always saves between the load and the save.</summary>
    private sealed class RacedRepository(InMemorySecretRepository inner) : ISecretRepository, IRevisionAwareSecretRepository
    {
        public ValueTask<Secret?> FindAsync(string tenantId, string normalizedName, CancellationToken cancellationToken = default) => inner.FindAsync(tenantId, normalizedName, cancellationToken);
        public ValueTask<bool> TryAddAsync(Secret secret, CancellationToken cancellationToken = default) => inner.TryAddAsync(secret, cancellationToken);
        public ValueTask SaveAsync(Secret secret, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<SecretRepositoryPage> ListPageAsync(string tenantId, SecretRepositoryListRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async ValueTask<SecretRevisionedRecord?> FindWithRevisionAsync(string tenantId, string normalizedName, CancellationToken cancellationToken = default) =>
            await FindAsync(tenantId, normalizedName, cancellationToken) is { } secret ? new SecretRevisionedRecord(secret, "1") : null;

        public ValueTask<SecretRevisionSaveResult> SaveWithRevisionAsync(Secret secret, string? expectedRevision, CancellationToken cancellationToken = default) =>
            new(new SecretRevisionSaveResult(SecretRevisionSaveStatus.Conflict));
    }
}
