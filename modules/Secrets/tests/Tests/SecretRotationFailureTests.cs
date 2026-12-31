using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Core.Management.Rotate;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Secrets.Tests;

/// <summary>Concurrent rotations, cancellation and writes interrupted before the secret is saved.</summary>
public sealed class SecretRotationFailureTests : IAsyncDisposable
{
    private const string Name = "payments.api";

    // Rotations of one secret wait for each other across the process, so a stuck one must not hold up the next test.
    private readonly string _tenantId = Guid.NewGuid().ToString("N");
    private readonly InMemorySecretRecordStore _secrets = new();
    private readonly GatedStore _store = new();
    private readonly ServiceProvider _provider;
    private readonly ISecretOperations _manager;

    public SecretRotationFailureTests()
    {
        var configuration = new ConfigurationBuilder().Build();
        _provider = new ServiceCollection()
            .AddSingleton<ISecretRecordStore>(_secrets)
            .AddSingleton<ISecretStoreRegistry>(new SecretStoreRegistry([_store]))
            .AddSecrets(configuration)
            .BuildServiceProvider();
        _manager = ActivatorUtilities.CreateInstance<DefaultSecretOperations>(_provider);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_store_without_rollback_support_refuses_pending_and_managed_secrets_before_writing(bool pending)
    {
        _store.Write = () => throw new InvalidOperationException("The store must not receive the value.");
        var request = new CreateSecretRequest { Name = Name, Value = "submitted", OwnerId = pending ? null : "owner" };

        if (pending)
            await Assert.ThrowsAsync<SecretStoreConfigurationException>(() => _manager.CreatePendingAsync(_tenantId, request));
        else
            await Assert.ThrowsAsync<SecretStoreConfigurationException>(() => _manager.CreateAsync(_tenantId, request));

        Assert.Null(await _secrets.FindAsync(_tenantId, Name));
    }

    [Fact]
    public async Task Cancelling_a_waiter_keeps_the_next_rotation_behind_the_current_writer()
    {
        await CreateAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var request = new RotateSecretRequest { Value = "new" };
        var finish = new TaskCompletionSource<SecretPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.Write = () =>
        {
            _store.Write = null;
            writing.SetResult();
            return finish.Task;
        };

        var first = _manager.RotateAsync(_tenantId, Name, request, timeout.Token);
        try
        {
            await writing.Task.WaitAsync(timeout.Token);
            using var cancelled = new CancellationTokenSource();
            var waiting = _manager.RotateAsync(_tenantId, "  PAYMENTS.API  ", request, cancelled.Token);
            Assert.False(waiting.IsCompleted);
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting).WaitAsync(timeout.Token);

            var next = _manager.RotateAsync(_tenantId, Name, request, timeout.Token);
            Assert.False(next.IsCompleted);
            finish.SetResult(SecretPayload.FromValue("new"));
            Assert.Equal(2, (await first.WaitAsync(timeout.Token)).CurrentVersion);
            Assert.Equal(3, (await next.WaitAsync(timeout.Token)).CurrentVersion);
        }
        finally
        {
            finish.TrySetResult(SecretPayload.FromValue("new"));
        }
    }

    [Fact]
    public async Task The_last_writer_retires_the_gate_even_after_a_waiter_cancels()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var first = await SecretRotationGate.EnterAsync(_tenantId, Name, timeout.Token);
        Task<SecretRotationGate> waiting;
        try
        {
            using var cancelled = new CancellationTokenSource();
            var abandoned = SecretRotationGate.EnterAsync(_tenantId, Name, cancelled.Token);
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned).WaitAsync(timeout.Token);
            waiting = SecretRotationGate.EnterAsync(_tenantId, Name, timeout.Token);
            Assert.False(waiting.IsCompleted);
        }
        finally
        {
            first.Exit();
        }

        var second = await waiting;
        var third = SecretRotationGate.EnterAsync(_tenantId, Name, timeout.Token);
        try
        {
            Assert.False(third.IsCompleted);
        }
        finally
        {
            second.Exit();
        }
        (await third).Exit();

        var later = await SecretRotationGate.EnterAsync(_tenantId, Name, timeout.Token);
        later.Exit();
        Assert.NotSame(first, later);
    }

    [Fact]
    public async Task A_busy_rotation_does_not_block_another_tenant_or_name()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var busy = await SecretRotationGate.EnterAsync(_tenantId, Name, timeout.Token);
        try
        {
            var otherName = await SecretRotationGate.EnterAsync(_tenantId, "other.name", timeout.Token);
            otherName.Exit();
            var otherTenant = await SecretRotationGate.EnterAsync("other-tenant", Name, timeout.Token);
            otherTenant.Exit();
        }
        finally
        {
            busy.Exit();
        }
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

        var rotation = _manager.RotateAsync(_tenantId, Name, new RotateSecretRequest { Value = "new" });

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

        var lost = await Assert.ThrowsAsync<SecretChangedException>(async () =>
            await _manager.RotateAsync(_tenantId, Name, new RotateSecretRequest { Value = "new" }));

        Assert.Equal("Secret changed concurrently.", lost.Message);
    }

    [Fact]
    public async Task A_Secret_Deleted_During_The_Write_Stays_Deleted()
    {
        await CreateAsync();
        ChangeSecretDuringWrite(secret => secret.Status = SecretStatus.Deleted);

        await Assert.ThrowsAsync<SecretNotFoundException>(async () =>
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
