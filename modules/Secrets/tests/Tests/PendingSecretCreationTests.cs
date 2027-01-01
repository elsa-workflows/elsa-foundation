using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class PendingSecretCreationTests
{
    private const string Tenant = "test-a";
    private const string Name = "owned.token";
    private static CreateSecretRequest Request => new() { Name = Name, Value = "submitted-value" };

    [Fact]
    public async Task Withdrawing_a_creation_frees_the_name_but_cannot_delete_its_successor()
    {
        await using var container = BuildProvider();
        await using var scope = container.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var service = provider.GetRequiredService<ISecretAdministration>();
        var records = provider.GetRequiredService<ISecretRecordStore>();
        var pending = await service.CreatePendingAsync(Tenant, Request);
        var original = await records.FindWithRevisionAsync(Tenant, Name);
        Assert.NotNull(original);
        await Assert.ThrowsAsync<SecretNameInUseException>(() => service.CreatePendingAsync(Tenant, Request));
        await pending.RollBackAsync();

        var history = await records.FindAsync(Tenant, Name);
        Assert.Equal(SecretStatus.Deleted, history!.Status);
        Assert.Equal(original.Secret.Id, history.Id);
        var successor = await service.CreatePendingAsync(Tenant, Request);
        var winner = await records.FindWithRevisionAsync(Tenant, Name);
        Assert.NotEqual(original.Secret.Id, winner!.Secret.Id);
        successor.Commit();
        await successor.RollBackAsync();
        await pending.RollBackAsync();
        Assert.Equal(winner.Revision, (await records.FindWithRevisionAsync(Tenant, Name))?.Revision);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => service.DeleteAsync(Tenant, Name));
    }

    [Fact]
    public async Task A_new_revision_blocks_cleanup_even_if_the_value_version_did_not_change()
    {
        await using var container = BuildProvider();
        await using var scope = container.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        var records = scope.ServiceProvider.GetRequiredService<ISecretRecordStore>();
        var creation = await service.CreatePendingAsync(Tenant, Request);
        var existing = (await records.FindWithRevisionAsync(Tenant, Name))!;
        existing.Secret.Description = "updated";
        var saved = await records.SaveAsync(existing.Secret, existing.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Saved, saved.Status);

        await creation.RollBackAsync();

        Assert.Equal(saved.Revision, (await records.FindWithRevisionAsync(Tenant, Name))?.Revision);
    }

    [Fact]
    public async Task When_audit_delivery_fails_before_handoff_the_first_failure_survives_and_the_write_is_retired()
    {
        var sink = new FailingAuditSink();
        await using var container = BuildProvider(audit: sink);
        await using var scope = container.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        var records = scope.ServiceProvider.GetRequiredService<ISecretRecordStore>();

        var error = await Assert.ThrowsAsync<TimeoutException>(() => service.CreatePendingAsync(Tenant, Request));

        Assert.Same(sink.FirstFailure, error);
        var retired = await records.FindAsync(Tenant, Name);
        Assert.NotNull(retired);
        Assert.Equal(SecretStatus.Deleted, retired.Status);
        Assert.Equal(["create", "rollback", "create"], sink.Attempts.Select(record => record.Operation));
        Assert.All(sink.Attempts, record => Assert.Equal(retired.Id, record.SecretId));
    }

    private static ServiceProvider BuildProvider(ISecretAuditSink? audit = null)
    {
        var services = new ServiceCollection()
            .AddSecretsCore()
            .AddScoped<ISecretCaller, Writer>()
            .Configure<SecretsOptions>(options => options.EncryptionKey = "local-test-key");
        if (audit is not null)
            services.AddSingleton(audit);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private sealed class Writer : ISecretCaller
    {
        public string ActorId => "writer";

        public Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, string? normalizedName, CancellationToken cancellationToken) =>
            Task.FromResult((permission, tenantId, normalizedName) == (PermissionKey.NormalizeRequirement(SecretAdministration.WritePermission), Tenant, Name)
                ? OperationAuthorization.Granted : OperationAuthorization.Forbidden);
    }

    private sealed class FailingAuditSink : ISecretAuditSink
    {
        public TimeoutException FirstFailure { get; } = new("First failure");
        public List<SecretOperationAuditRecord> Attempts { get; } = [];

        public ValueTask RecordAsync(SecretOperationAuditRecord record, CancellationToken cancellationToken)
        {
            Attempts.Add(record);
            throw Attempts.Count == 1 ? FirstFailure : new InvalidOperationException("Subsequent failure");
        }
    }
}
