using System.Security.Claims;
using System.Text.Json;
using Elsa.Foundation.Identity;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Management.Create;
using Elsa.Secrets.Core.Resolution;
using Elsa.Serialization.Core;
using Elsa.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretAuditTests : IDisposable
{
    private const string TenantId = "tenant-1";
    private readonly RecordingSecretAuditSink _auditSink = new();
    private readonly RecordingLogger<CreateSecret> _createLog = new();
    private readonly RecordingLogger<SecretEditor> _editorLog = new();
    private readonly ServiceProvider _provider;
    private readonly ISecretOperations _operations;
    private readonly ISecretValueResolver _resolver;

    public SecretAuditTests()
    {
        var services = new ServiceCollection().AddSecrets();
        services.Configure<SecretsOptions>(options => options.EncryptionKey = "audit-test-encryption-key");
        services.Configure<FoundationIdentityOptions>(options => options.NormalizedAuthenticationTypes = new HashSet<string> { "test" });
        services.RemoveAll<ISecretAuditSink>();
        services.AddSingleton<ISecretAuditSink>(_auditSink);
        services.AddSingleton<ILogger<CreateSecret>>(_createLog);
        services.AddSingleton<ILogger<SecretEditor>>(_editorLog);
        _provider = services.BuildServiceProvider();
        _operations = ActivatorUtilities.CreateInstance<DefaultSecretOperations>(_provider);
        _resolver = _provider.GetRequiredService<ISecretValueResolver>();
    }

    [Fact]
    public async Task Lifecycle_And_Resolve_Emit_Audit_Records_Without_Values()
    {
        var created = await _operations.CreateAsync(TenantId, new CreateSecretRequest { Name = "payments.api", Value = "audit-secret-value" });
        await _operations.TestAsync(TenantId, "payments.api");
        await _resolver.ResolveAsync(TenantId, new SecretReference("payments.api"));

        Assert.Contains(_auditSink.Records, x => x.Operation == "create" && x.Outcome == "succeeded");
        Assert.Contains(_auditSink.Records, x => x.Operation == "test" && x.Outcome == "succeeded");
        Assert.Contains(_auditSink.Records, x => x.Operation == "resolve" && x.Outcome == "succeeded");
        Assert.All(_auditSink.Records, record =>
        {
            Assert.Equal(TenantId, record.TenantId);
            Assert.Equal(created.Id, record.SecretId);
        });
        Assert.DoesNotContain(_auditSink.Records, x => (x.Reason ?? "").Contains("audit-secret-value", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reusing_a_name_keeps_the_two_audit_histories_separate()
    {
        const string name = "payments.api";
        var first = await _operations.CreateAsync(TenantId, new CreateSecretRequest { Name = name, Value = "first" });
        await _operations.DeleteAsync(TenantId, name);
        var second = await _operations.CreateAsync(TenantId, new CreateSecretRequest { Name = name, Value = "second" });
        await Assert.ThrowsAsync<SecretVersionConflictException>(() =>
            _operations.RotateAsync(TenantId, name, new RotateSecretRequest { ExpectedVersion = 2, Value = "new" }));
        await _operations.RevokeAsync(TenantId, name);
        await _resolver.ResolveAsync(TenantId, new SecretReference(name));

        Assert.NotEqual(first.Id, second.Id);
        Assert.All(_auditSink.Records, record => Assert.Equal(name, record.SecretName));
        Assert.Equal(
            [
                ("create", "succeeded", first.Id),
                ("delete", "succeeded", first.Id),
                ("create", "succeeded", second.Id),
                ("rotate", "failed", second.Id),
                ("revoke", "succeeded", second.Id),
                ("resolve", "failed", second.Id)
            ],
            _auditSink.Records.Select(record => (record.Operation, record.Outcome, record.SecretId)));
    }

    [Fact]
    public async Task A_save_that_loses_the_secret_still_identifies_the_record_it_loaded()
    {
        const string name = "payments.api";
        var first = await _operations.CreateAsync(TenantId, new CreateSecretRequest { Name = name, Value = "first" });
        var editor = _provider.GetRequiredService<SecretEditor>();

        await Assert.ThrowsAsync<SecretNotFoundException>(() =>
            editor.EditAsync(TenantId, name, "update", _ => _operations.DeleteAsync(TenantId, name), CancellationToken.None));

        var failure = Assert.Single(_auditSink.Records, record => record.Operation == "update");
        Assert.Equal("failed", failure.Outcome);
        Assert.Equal(first.Id, failure.SecretId);
    }

    [Fact]
    public async Task An_owner_mismatch_does_not_identify_the_secret_that_holds_the_name()
    {
        const string name = "payments.api";
        await _operations.CreateAsync(TenantId, new CreateSecretRequest { Name = name, Value = "replacement" });
        _auditSink.Records.Clear();

        await _resolver.ResolveOwnedAsync(TenantId, name, "old-owner");
        await Assert.ThrowsAsync<SecretNameInUseException>(() => _operations.DeleteAsync(TenantId, name, "old-owner"));

        Assert.Equal(["resolve", "delete"], _auditSink.Records.Select(record => record.Operation));
        Assert.All(_auditSink.Records, record =>
        {
            Assert.Equal("failed", record.Outcome);
            Assert.Null(record.SecretId);
        });
    }

    [Fact]
    public async Task A_missing_secret_has_an_explicit_null_id_and_omitting_the_field_is_invalid()
    {
        await _resolver.ResolveAsync(TenantId, new SecretReference("missing"));
        var record = Assert.Single(_auditSink.Records);

        var json = JsonSerializer.SerializeToNode(record, JsonBaseline.Options)!.AsObject();
        Assert.Null(record.SecretId);
        Assert.Equal(record, json.Deserialize<SecretOperationAuditRecord>(JsonBaseline.Options));
        Assert.True(json.Remove("secretId"));
        Assert.Throws<JsonException>(() => json.Deserialize<SecretOperationAuditRecord>(JsonBaseline.Options));
    }

    [Theory]
    [InlineData(IdentityClaimTypes.UserId)]
    [InlineData(ClaimTypes.NameIdentifier)]
    [InlineData("sub")]
    public async Task An_operation_names_the_signed_in_caller(string claimType)
    {
        var http = _provider.GetRequiredService<IHttpContextAccessor>();
        http.HttpContext = new DefaultHttpContext { User = new([Caller("mallory", authenticationType: null), Caller("alice", "test")]) };

        await _operations.CreateAsync(TenantId, new CreateSecretRequest { Name = "payments.api", Value = "audit-secret-value" });
        await _resolver.ResolveAsync(TenantId, new SecretReference("payments.api"));
        await _resolver.ResolveAsync(TenantId, new SecretReference("missing"));
        http.HttpContext = null;
        await _operations.DeleteAsync(TenantId, "payments.api");

        Assert.Equal([("create", "alice"), ("resolve", "alice"), ("resolve", "alice"), ("delete", null)],
            _auditSink.Records.Select(record => (record.Operation, record.ActorId)));

        ClaimsIdentity Caller(string userId, string? authenticationType) =>
            new([new Claim(IdentityClaimTypes.Normalized, "v1"), new Claim(claimType, userId)], authenticationType);
    }

    [Fact]
    public void Default_Audit_Sink_Is_The_Visible_Logging_Sink()
    {
        using var provider = new ServiceCollection().AddSecrets().BuildServiceProvider();

        var sink = provider.GetRequiredService<ISecretAuditSink>();

        Assert.IsType<LoggingSecretAuditSink>(sink);
    }

    [Fact]
    public async Task Failed_Operation_Emits_Failed_Audit_Record_Without_Secret_Material()
    {
        await _operations.CreateAsync(TenantId, new CreateSecretRequest { Name = "dup.secret", Value = "audit-secret-value" });
        _auditSink.Records.Clear();

        await Assert.ThrowsAsync<SecretNameInUseException>(async () =>
            await _operations.CreateAsync(TenantId, new CreateSecretRequest { Name = "dup.secret", Value = "audit-secret-value" }));

        var failure = Assert.Single(_auditSink.Records, record => record.Operation == "create" && record.Outcome == "failed");
        Assert.Equal("dup.secret", failure.SecretName);
        Assert.Null(failure.SecretId);
        Assert.Equal(nameof(SecretNameInUseException), failure.Reason);
        Assert.DoesNotContain("audit-secret-value", failure.Reason ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain("audit-secret-value", failure.SecretName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_audit_export_cannot_turn_a_committed_creation_into_a_name_conflict()
    {
        const string name = "payments.key";
        _auditSink.Failure = new SecretNameInUseException(name);

        var created = await _operations.CreateAsync(TenantId, new CreateSecretRequest { Name = name, Value = "initial" });

        Assert.Equal(created.Id, (await _operations.FindAsync(TenantId, name))!.Id);
        AssertCommittedAudit(_createLog, "create", created.Id, nameof(SecretNameInUseException));
    }

    [Fact]
    public async Task A_failed_audit_export_cannot_turn_a_committed_rotation_into_a_failed_write()
    {
        const string name = "payments.key";
        var created = await _operations.CreateAsync(TenantId, new CreateSecretRequest { Name = name, Value = "initial" });
        _auditSink.Records.Clear();
        _auditSink.Failure = new TimeoutException("private export detail");

        var rotated = await _operations.RotateAsync(TenantId, name, new RotateSecretRequest { ExpectedVersion = 1, Value = "private replacement" });

        Assert.Equal(2, rotated.CurrentVersion);
        Assert.Equal(2, (await _operations.FindAsync(TenantId, name))!.CurrentVersion);
        var warning = AssertCommittedAudit(_editorLog, "rotate", created.Id, nameof(TimeoutException));
        Assert.DoesNotContain("private", warning.Message, StringComparison.Ordinal);
    }

    private LogEntry AssertCommittedAudit(RecordingLogger logger, string operation, string id, string failureType)
    {
        var record = Assert.Single(_auditSink.Records);
        Assert.Equal(operation, record.Operation);
        Assert.Equal(id, record.SecretId);
        Assert.Equal("succeeded", record.Outcome);
        var warning = Assert.Single(logger.Warnings);
        Assert.Equal(operation, warning.Fields["Operation"]);
        Assert.Equal(id, warning.Fields["SecretId"]);
        Assert.Equal("succeeded", warning.Fields["Outcome"]);
        Assert.Equal(failureType, warning.Fields["FailureType"]);
        Assert.Null(warning.Exception);
        return warning;
    }

    [Fact]
    public async Task An_audit_failure_preserves_the_edit_error_and_keeps_exception_details_out_of_the_warning()
    {
        const string privateDetail = "sensitive audit detail";
        _auditSink.Failure = new TimeoutException(privateDetail);

        await Assert.ThrowsAsync<SecretNotFoundException>(() =>
            _operations.UpdateAsync(TenantId, "absent.secret", "New label"));

        var record = Assert.Single(_auditSink.Records);
        Assert.Equal("update", record.Operation);
        Assert.Null(record.SecretId);
        Assert.Equal("failed", record.Outcome);
        Assert.Equal(nameof(SecretNotFoundException), record.Reason);
        var warning = Assert.Single(_editorLog.Warnings);
        Assert.Equal("update", warning.Fields["Operation"]);
        Assert.Equal(nameof(TimeoutException), warning.Fields["FailureType"]);
        Assert.Null(warning.Exception);
        Assert.DoesNotContain(privateDetail, warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_broken_logging_provider_cannot_mask_either_a_commit_or_a_genuine_conflict()
    {
        _auditSink.Failure = new TimeoutException();
        var logger = new FailingLogger();
        var operations = ActivatorUtilities.CreateInstance<DefaultSecretOperations>(_provider, logger);
        var request = new CreateSecretRequest { Name = "payments.key", Value = "initial" };

        var created = await operations.CreateAsync(TenantId, request);
        await Assert.ThrowsAsync<SecretNameInUseException>(() => operations.CreateAsync(TenantId, request));

        Assert.Equal(created.Id, (await _operations.FindAsync(TenantId, request.Name))!.Id);
        Assert.Equal(2, logger.Attempts);
    }

    private sealed class FailingLogger : ILogger<CreateSecret>
    {
        public int Attempts { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Attempts++;
            throw new InvalidOperationException();
        }
    }

    public void Dispose() => _provider.Dispose();

    private sealed class RecordingSecretAuditSink : ISecretAuditSink
    {
        public List<SecretOperationAuditRecord> Records { get; } = [];
        public Exception? Failure { get; set; }

        public ValueTask RecordAsync(SecretOperationAuditRecord record, CancellationToken cancellationToken = default)
        {
            Records.Add(record);
            return Failure is null ? ValueTask.CompletedTask : ValueTask.FromException(Failure);
        }
    }
}
