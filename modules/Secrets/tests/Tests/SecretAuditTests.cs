using System.Security.Claims;
using Elsa.Foundation.Identity;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Resolution;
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
        services.AddSingleton<ILogger<SecretEditor>>(_editorLog);
        _provider = services.BuildServiceProvider();
        _operations = ActivatorUtilities.CreateInstance<DefaultSecretOperations>(_provider);
        _resolver = _provider.GetRequiredService<ISecretValueResolver>();
    }

    [Fact]
    public async Task Lifecycle_And_Resolve_Emit_Audit_Records_Without_Values()
    {
        await _operations.CreateAsync(TenantId, new CreateSecretRequest { Name = "payments.api", Value = "audit-secret-value" });
        await _operations.TestAsync(TenantId, "payments.api");
        await _resolver.ResolveAsync(TenantId, new SecretReference("payments.api"));

        Assert.Contains(_auditSink.Records, x => x.Operation == "create" && x.Outcome == "succeeded");
        Assert.Contains(_auditSink.Records, x => x.Operation == "test" && x.Outcome == "succeeded");
        Assert.Contains(_auditSink.Records, x => x.Operation == "resolve" && x.Outcome == "succeeded");
        Assert.All(_auditSink.Records, x => Assert.Equal(TenantId, x.TenantId));
        Assert.DoesNotContain(_auditSink.Records, x => (x.Reason ?? "").Contains("audit-secret-value", StringComparison.Ordinal));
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

        var failure = Assert.Single(_auditSink.Records.Where(x => x.Operation == "create" && x.Outcome == "failed"));
        Assert.Equal("dup.secret", failure.SecretName);
        Assert.Equal(nameof(SecretNameInUseException), failure.Reason);
        Assert.DoesNotContain("audit-secret-value", failure.Reason ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain("audit-secret-value", failure.SecretName, StringComparison.Ordinal);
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
        Assert.Equal("failed", record.Outcome);
        Assert.Equal(nameof(SecretNotFoundException), record.Reason);
        var warning = Assert.Single(_editorLog.Warnings);
        Assert.Equal("update", warning.Fields["Operation"]);
        Assert.Equal(nameof(TimeoutException), warning.Fields["FailureType"]);
        Assert.Null(warning.Exception);
        Assert.DoesNotContain(privateDetail, warning.Message, StringComparison.Ordinal);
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
