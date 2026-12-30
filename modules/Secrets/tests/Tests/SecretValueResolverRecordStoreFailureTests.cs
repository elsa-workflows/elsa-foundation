using System.Net.Sockets;
using System.Text.Json;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static Elsa.Secrets.Core.Resolution.SecretResolutionFailureCode;

namespace Elsa.Secrets.Tests;

/// <summary>
/// The resolver reports record store failures without exposing exception text. Outages are transient
/// (<see cref="SecretResolutionFailureCode.StoreUnavailable"/>). An unreadable row or identity is a permanent
/// failure (<see cref="SecretResolutionFailureCode.CorruptState"/>). Cancellation propagates, and invalid names
/// never reach the record store.
/// </summary>
public sealed class SecretValueResolverRecordStoreFailureTests : IDisposable
{
    private const string StoreDetail = "record-store-detail-sentinel read from secrets-db.internal failed";
    private const string RetryMessage = "An exception has been raised that is likely due to a transient failure.";
    private const int SqliteError = 1;
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;
    private const int SqliteCorrupt = 11;

    private static readonly SecretReadFailure[] Failures =
    [
        .. SecretReadFailure.Common(StoreDetail),
        new("retry wrapped a transient provider failure",
            () => new InvalidOperationException(RetryMessage, new ProviderException(StoreDetail, isTransient: true)), StoreUnavailable),
        new("provider wrapped an unreachable host",
            () => new ProviderException(StoreDetail, innerException: new SocketException((int)SocketError.HostUnreachable)), StoreUnavailable),
        new("nested provider timeout",
            () => new ProviderException(StoreDetail, innerException: new ProviderException(StoreDetail, innerException: new TimeoutException())), StoreUnavailable),
        new("provider stream ended early",
            () => new ProviderException(StoreDetail, innerException: new EndOfStreamException()), StoreUnavailable),
        new("connection refused SQLSTATE 08004", () => new ProviderException(StoreDetail, sqlState: "08004"), StoreUnavailable),
        new("nested transient provider failure",
            () => new ProviderException(StoreDetail, innerException: new ProviderException(StoreDetail, isTransient: true)), StoreUnavailable),
        new("SQLite busy", () => new SqliteException(StoreDetail, SqliteBusy), StoreUnavailable),
        new("SQLite locked", () => new SqliteException(StoreDetail, SqliteLocked), StoreUnavailable),
        new("undefined column SQLSTATE 42703", () => new ProviderException(StoreDetail, sqlState: "42703"), CorruptState),
        new("retry wrapped an undefined column",
            () => new InvalidOperationException(RetryMessage, new ProviderException(StoreDetail, sqlState: "42703")), CorruptState),
        new("SQLite error", () => new SqliteException(StoreDetail, SqliteError), CorruptState),
        new("SQLite corrupt", () => new SqliteException(StoreDetail, SqliteCorrupt), CorruptState),
        new("invalid JSON", () => new JsonException(StoreDetail), CorruptState),
        new("invalid data", () => new InvalidDataException(StoreDetail), CorruptState),
        new("unreadable schema version", () => new EfSchemaVersionSkewException("secrets", "99", "1", ["1"]), CorruptState)
    ];

    private readonly FailingSecretRecordStore _recordStore = new();
    private readonly ServiceProvider _provider;
    private readonly ISecretValueResolver _resolver;

    public SecretValueResolverRecordStoreFailureTests()
    {
        var services = new ServiceCollection().AddSecrets();
        services.Configure<SecretsOptions>(options => options.EncryptionKey = "record-store-failure-test-encryption-key");
        services.RemoveAll<ISecretRecordStore>();
        services.AddSingleton<ISecretRecordStore>(_recordStore);
        _provider = services.BuildServiceProvider();
        _resolver = _provider.GetRequiredService<ISecretValueResolver>();
    }

    public void Dispose() => _provider.Dispose();

    public static TheoryData<string> RecordStoreFailures => new(Failures.Select(failure => failure.Scenario));

    [Theory]
    [MemberData(nameof(RecordStoreFailures))]
    public async Task A_record_store_read_failure_is_classified_without_exposing_its_message(string scenario)
    {
        var failure = Failures.Single(candidate => candidate.Scenario == scenario);
        _recordStore.Failure = failure.CreateException();

        var resolved = await _resolver.ResolveAsync("tenant-1", new SecretReference("payments.api"));

        Assert.False(resolved.Succeeded);
        Assert.Null(resolved.Value);
        Assert.Equal(failure.Expected, resolved.FailureCode);
        Assert.Equal(failure.Expected == StoreUnavailable ? "Secret metadata could not be read." : "Secret metadata is unusable.", resolved.Error);
        Assert.Equal(1, _recordStore.Reads);
    }

    [Fact]
    public async Task A_canceled_resolution_propagates_as_a_cancellation()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        _recordStore.Failure = new OperationCanceledException(cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _resolver.ResolveAsync("tenant-1", new SecretReference("payments.api"), cancellation.Token).AsTask());
        Assert.Equal(1, _recordStore.Reads);
    }

    [Fact]
    public async Task An_invalid_name_returns_not_found_without_reading_the_record_store()
    {
        var resolved = await _resolver.ResolveAsync("tenant-1", new SecretReference("payments api!"));

        Assert.Equal(SecretResolutionFailureCode.NotFound, resolved.FailureCode);
        Assert.Equal(0, _recordStore.Reads);
    }

    /// <summary>Only reads are expected. Each read throws <see cref="Failure"/>.</summary>
    private sealed class FailingSecretRecordStore : ISecretRecordStore
    {
        public Exception Failure { get; set; } = new InvalidOperationException(StoreDetail);

        public int Reads { get; private set; }

        public ValueTask<Secret?> FindAsync(string tenantId, string normalizedName, CancellationToken cancellationToken = default)
        {
            Reads++;
            throw Failure;
        }

        public ValueTask<bool> TryAddAsync(Secret secret, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<SecretRevisionedRecord?> FindWithRevisionAsync(string tenantId, string normalizedName, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<SecretRevisionSaveResult> SaveAsync(Secret secret, string? expectedRevision, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<SecretRecordStorePage> ListPageAsync(string tenantId, SecretRecordStoreListRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
