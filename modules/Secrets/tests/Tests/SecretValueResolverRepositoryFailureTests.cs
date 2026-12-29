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
/// When reading the secret's metadata fails, the resolver reports a result rather than a throw, with none of the
/// repository's exception text, classified by what failed: an outage of the repository
/// is <see cref="SecretResolutionFailureCode.StoreUnavailable"/>, transient, and a row or identity the repository
/// cannot serve is <see cref="SecretResolutionFailureCode.CorruptState"/>, permanent. A canceled resolution stays a
/// cancellation, and a name the validator refuses never reaches the repository.
/// </summary>
public sealed class SecretValueResolverRepositoryFailureTests : IDisposable
{
    private const string StoreDetail = "repository-detail-sentinel read from secrets-db.internal failed";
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

    private readonly FailingSecretRepository _repository = new();
    private readonly ServiceProvider _provider;
    private readonly ISecretValueResolver _resolver;

    public SecretValueResolverRepositoryFailureTests()
    {
        var services = new ServiceCollection().AddSecrets();
        services.Configure<SecretsOptions>(options => options.EncryptionKey = "repository-failure-test-encryption-key");
        services.RemoveAll<ISecretRepository>();
        services.AddSingleton<ISecretRepository>(_repository);
        _provider = services.BuildServiceProvider();
        _resolver = _provider.GetRequiredService<ISecretValueResolver>();
    }

    public void Dispose() => _provider.Dispose();

    public static TheoryData<string> RepositoryFailures => new(Failures.Select(failure => failure.Scenario));

    [Theory]
    [MemberData(nameof(RepositoryFailures))]
    public async Task A_repository_read_failure_is_classified_without_its_text(string scenario)
    {
        var failure = Failures.Single(candidate => candidate.Scenario == scenario);
        _repository.Failure = failure.CreateException();

        var resolved = await _resolver.ResolveAsync("tenant-1", new SecretReference("payments.api"));

        Assert.False(resolved.Succeeded);
        Assert.Null(resolved.Value);
        Assert.Equal(failure.Expected, resolved.FailureCode);
        Assert.Equal(failure.Expected == StoreUnavailable ? "Secret metadata could not be read." : "Secret metadata is unusable.", resolved.Error);
        Assert.Equal(1, _repository.Reads);
    }

    [Fact]
    public async Task A_canceled_resolution_propagates_as_a_cancellation()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        _repository.Failure = new OperationCanceledException(cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _resolver.ResolveAsync("tenant-1", new SecretReference("payments.api"), cancellation.Token).AsTask());
        Assert.Equal(1, _repository.Reads);
    }

    [Fact]
    public async Task A_name_the_validator_refuses_is_not_found_without_reading_the_repository()
    {
        var resolved = await _resolver.ResolveAsync("tenant-1", new SecretReference("payments api!"));

        Assert.Equal(SecretResolutionFailureCode.NotFound, resolved.FailureCode);
        Assert.Equal(0, _repository.Reads);
    }

    /// <summary>A secret repository whose reads throw <see cref="Failure"/>; nothing else is called.</summary>
    private sealed class FailingSecretRepository : ISecretRepository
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

        public ValueTask<SecretRepositoryPage> ListPageAsync(string tenantId, SecretRepositoryListRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
