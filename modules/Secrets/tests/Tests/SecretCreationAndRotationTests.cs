using Elsa.Primitives.Contracts;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretCreationAndRotationTests : IDisposable
{
    private const string TenantId = "tenant-1";
    private static readonly DateTimeOffset CreatedNow = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RotatedNow = CreatedNow.AddDays(1);

    private readonly FakeTimeProvider _timeProvider = new(CreatedNow);
    private readonly TestIdentities _identities = new();
    private readonly DelayedAuditSink _audit;
    private readonly ServiceProvider _provider;
    private readonly ISecretOperations _operations;
    private readonly ISecretRecordStore _recordStore;

    public SecretCreationAndRotationTests()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Elsa:Secrets:EncryptionKey"] = "tests-only-secret-key" })
            .Build();

        _audit = new DelayedAuditSink(_timeProvider);
        var services = new ServiceCollection()
            .AddSingleton<ISecretAuditSink>(_audit)
            .AddKeyedSingleton<IIdentityGenerator>(typeof(Secret), _identities)
            .AddSingleton<TimeProvider>(_timeProvider)
            .AddSecrets(configuration);
        _provider = services.BuildServiceProvider();
        _operations = ActivatorUtilities.CreateInstance<DefaultSecretOperations>(_provider);
        _recordStore = _provider.GetRequiredService<ISecretRecordStore>();
    }

    [Theory]
    [InlineData(' ', 1)]
    [InlineData('x', SecretNameConstraints.MaximumIdLength + 1)]
    public async Task Creation_rejects_an_id_that_cannot_be_used_on_deletion(char character, int length)
    {
        const string name = "payments.api";
        _identities.NextId = new string(character, length);
        var request = new CreateSecretRequest { Name = name, Value = "example" };

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _operations.CreateAsync(TenantId, request));

        Assert.Null(await _recordStore.FindAsync(TenantId, name));
    }

    [Fact]
    public async Task Creation_uses_the_configured_clock_and_allocates_the_id_once()
    {
        var created = await _operations.CreateAsync(TenantId, new CreateSecretRequest
        {
            Name = "payments.api",
            TypeName = SecretTypeNames.Text,
            StoreName = SecretStoreNames.Encrypted,
            Value = "secret-value"
        });

        Assert.Equal(CreatedNow, created.CreatedAt);
        Assert.Equal("test-000001", created.Id);

        var stored = (await _recordStore.FindAsync(TenantId, "payments.api"))!;
        Assert.Equal(created.Id, stored.Id);
        Assert.Equal(1, _identities.Count);
        Assert.Equal(CreatedNow, stored.CreatedAt);
        var version = Assert.Single(stored.Versions);
        Assert.Equal(CreatedNow, version.CreatedAt);
    }

    [Fact]
    public async Task Rotation_timestamps_the_new_version_with_the_configured_clock()
    {
        await _operations.CreateAsync(TenantId, new CreateSecretRequest
        {
            Name = "payments.api",
            TypeName = SecretTypeNames.Text,
            StoreName = SecretStoreNames.Encrypted,
            Value = "old-value"
        });

        _timeProvider.SetUtcNow(RotatedNow);
        await _operations.RotateAsync(TenantId, "payments.api", new RotateSecretRequest { Value = "new-value" });

        var stored = (await _recordStore.FindAsync(TenantId, "payments.api"))!;
        var newVersion = Assert.Single(stored.Versions, x => x.Version == 2);
        Assert.Equal(RotatedNow, newVersion.CreatedAt);

        var originalVersion = Assert.Single(stored.Versions, x => x.Version == 1);
        Assert.Equal(CreatedNow, originalVersion.CreatedAt);
    }

    [Theory]
    [InlineData(2001)]
    [InlineData(2099)]
    public async Task Metadata_and_operations_agree_at_the_expiry_boundary(int year)
    {
        const string name = "payments.api";
        var expiresAt = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero);
        _timeProvider.SetUtcNow(expiresAt.AddTicks(-1));
        var created = await _operations.CreateAsync(TenantId, new CreateSecretRequest
        {
            Name = name,
            ExpiresAt = expiresAt,
            Value = "value"
        });

        Assert.Equal(1, created.CurrentVersion);
        Assert.Equal(expiresAt, created.ExpiresAt);
        var resolver = _provider.GetRequiredService<ISecretValueResolver>();
        var reference = new SecretReference(name);
        var active = new SecretQuery(ActiveOnly: true);
        Assert.Equal(1, (await _operations.FindAsync(TenantId, name))!.CurrentVersion);
        Assert.True((await _operations.TestAsync(TenantId, name)).Succeeded);
        var resolved = await resolver.ResolveAsync(TenantId, reference);
        Assert.True(resolved.Succeeded);
        Assert.Equal(1, resolved.Metadata!.CurrentVersion);

        // A second clock read while mapping this page would drop the version that the filter admitted.
        _timeProvider.AutoAdvanceAmount = TimeSpan.FromTicks(1);
        var listed = Assert.Single((await _operations.ListAsync(TenantId, active)).Items);
        Assert.Equal(1, listed.CurrentVersion);
        _timeProvider.AutoAdvanceAmount = TimeSpan.Zero;
        _timeProvider.SetUtcNow(expiresAt);

        Assert.Empty((await _operations.ListAsync(TenantId, active)).Items);
        var expired = await _operations.FindAsync(TenantId, name);
        Assert.NotNull(expired);
        Assert.Null(expired.CurrentVersion);
        Assert.Null(expired.ExpiresAt);
        Assert.Equal("inactive", (await _operations.TestAsync(TenantId, name)).Code);
        Assert.Equal(SecretResolutionFailureCode.Expired, (await resolver.ResolveAsync(TenantId, reference)).FailureCode);
    }

    [Fact]
    public async Task Create_preserves_the_creation_time_when_the_version_expires_before_the_response()
    {
        const string name = "payments.api";
        _audit.Delay = TimeSpan.FromTicks(1);

        var result = await _operations.CreateAsync(TenantId, new CreateSecretRequest
        {
            Name = name,
            ExpiresAt = CreatedNow.AddTicks(1),
            Value = "original"
        });

        Assert.Equal(CreatedNow, result.CreatedAt);
        Assert.Null(result.CurrentVersion);
        Assert.Null(result.ExpiresAt);
        var stored = await _recordStore.FindAsync(TenantId, name);
        var version = Assert.Single(stored!.Versions);
        Assert.Equal(CreatedNow, version.CreatedAt);
        Assert.Equal(CreatedNow.AddTicks(1), version.ExpiresAt);
    }

    [Fact]
    public async Task Rotate_returns_no_current_version_if_the_replacement_expires_before_the_response()
    {
        const string name = "payments.api";
        await _operations.CreateAsync(TenantId, new CreateSecretRequest { Name = name, Value = "original" });
        _timeProvider.SetUtcNow(RotatedNow);
        _audit.Delay = TimeSpan.FromTicks(1);

        var result = await _operations.RotateAsync(TenantId, name, new RotateSecretRequest
        {
            ExpectedVersion = 1,
            ExpiresAt = RotatedNow.AddTicks(1),
            Value = "replacement"
        });

        Assert.Null(result.CurrentVersion);
        Assert.Null(result.ExpiresAt);
        var stored = await _recordStore.FindAsync(TenantId, name);
        var replacement = Assert.Single(stored!.Versions, version => version.Version == 2);
        Assert.Equal(RotatedNow, replacement.CreatedAt);
        Assert.Equal(RotatedNow.AddTicks(1), replacement.ExpiresAt);
    }

    [Fact]
    public async Task Rotation_accepts_the_expected_version_while_the_injected_clock_says_it_is_active()
    {
        const string name = "payments.api";
        await _operations.CreateAsync(TenantId, new CreateSecretRequest
        {
            Name = name, ExpiresAt = CreatedNow.AddHours(1), Value = "original"
        });

        var result = await _operations.RotateAsync(TenantId, name, new RotateSecretRequest
        {
            ExpectedVersion = 1, Value = "replacement"
        });

        Assert.Equal(2, result.CurrentVersion);
    }

    public void Dispose() => _provider.Dispose();

    private sealed class TestIdentities : IIdentityGenerator
    {
        public int Count { get; private set; }
        public string? NextId { get; set; }

        public string Generate()
        {
            Count++;
            return NextId ?? $"test-{Count:D6}";
        }
    }

    private sealed class DelayedAuditSink(FakeTimeProvider clock) : ISecretAuditSink
    {
        public TimeSpan Delay { get; set; }

        public ValueTask RecordAsync(SecretOperationAuditRecord record, CancellationToken cancellationToken)
        {
            clock.Advance(Delay);
            return ValueTask.CompletedTask;
        }
    }
}
