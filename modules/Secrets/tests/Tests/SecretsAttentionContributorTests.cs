using System.Security.Claims;
using Elsa.Attention.Core;
using Elsa.Secrets.Attention;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Persistence;
using Elsa.Secrets.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Microsoft.Extensions.Time.Testing;

namespace Elsa.Secrets.Tests;

public sealed class SecretsAttentionContributorTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-07-13T10:00:00Z");

    [Fact]
    public async Task EvaluatesExpiredRevokedAndConfiguredSoonExpiringConditionsOnce()
    {
        var recordStore = new FixedSecretPageStore(
        [
            Secret("expired", SecretStatus.Active, Now.AddDays(-1), "expired-value"),
            Secret("revoked", SecretStatus.Revoked, Now.AddDays(90), "revoked-value"),
            Secret("soon", SecretStatus.Active, Now.AddDays(10), "soon-value"),
            Secret("later", SecretStatus.Active, Now.AddDays(11), "later-value")
        ]);
        var contributor = CreateContributor(recordStore);

        var result = await contributor.EvaluateAsync(Context(1, new Dictionary<string, string> { ["soonExpiringDays"] = "10" }));

        Assert.Equal(1, recordStore.CallCount);
        Assert.Equal("tenant-1", recordStore.TenantId);
        Assert.Equal(3, result.TotalCount);
        Assert.False(result.IsTruncated);
        Assert.Equal([AttentionSeverity.Critical, AttentionSeverity.Critical, AttentionSeverity.Warning], result.Items.Select(x => x.Severity));
        Assert.Contains(result.Items, x => x.Id == "secret:expired" && x.Title == "A secret has expired");
        Assert.Contains(result.Items, x => x.Id == "secret:revoked" && x.Title == "A secret has been revoked");
        Assert.Contains(result.Items, x => x.Id == "secret:soon" && x.Title == "A secret expires soon");
        Assert.DoesNotContain(result.Items, x => x.Id == "secret:later");
    }

    [Fact]
    public async Task CompletesEvaluationBeyondNormalPageSizeAndReturnsExactBoundedTotal()
    {
        var secrets = Enumerable.Range(0, 125)
            .Select(index => Secret($"healthy-{index:D3}", SecretStatus.Active, Now.AddDays(90)))
            .Concat(Enumerable.Range(0, 7).Select(index => Secret($"expired-{index:D3}", SecretStatus.Active, Now.AddDays(-index - 1))))
            .ToArray();
        var recordStore = new FixedSecretPageStore(secrets);
        var contributor = CreateContributor(recordStore);

        var result = await contributor.EvaluateAsync(Context(1));

        Assert.Equal(1, recordStore.CallCount);
        Assert.Equal(7, result.TotalCount);
        Assert.True(result.IsTruncated);
        Assert.Equal(5, result.Items.Count);
    }

    [Fact]
    public async Task SecretsDeletedUnderAReusedNameDoNotCountAgainstTheBoundedQuery()
    {
        var recordStore = new InMemorySecretRecordStore();
        for (var deletion = 0; deletion < SecretRecordStoreListRequest.MaximumTake; deletion++)
        {
            var deleted = Secret($"reused-{deletion:D3}", SecretStatus.Deleted, Now.AddDays(-1));
            deleted.Name = "reused.name";
            await recordStore.TryAddAsync(deleted);
        }

        await recordStore.TryAddAsync(Secret("revoked", SecretStatus.Revoked, Now.AddDays(90)));
        var contributor = CreateContributor(recordStore);

        var result = await contributor.EvaluateAsync(Context(1));

        Assert.Equal("secret:revoked", Assert.Single(result.Items).Id);
        Assert.Equal(1, result.TotalCount);
    }

    [Fact]
    public async Task EmitsOnlyRestrictedAllowlistedMetadataWithStableIdentityGenerationAndDestination()
    {
        var secret = Secret("secret-id", SecretStatus.Revoked, Now.AddDays(90), "credential-value");
        secret.Name = "provider.api-key";
        secret.DisplayName = "Provider API key";
        secret.Description = "credential-description";
        secret.Versions[0].Payload.Metadata["token"] = "payload-metadata";
        var contributor = CreateContributor(new FixedSecretPageStore([secret]));

        var first = Assert.Single((await contributor.EvaluateAsync(Context(1))).Items);
        var second = Assert.Single((await contributor.EvaluateAsync(Context(1))).Items);
        var serialized = System.Text.Json.JsonSerializer.Serialize(first);

        Assert.Equal("secret:secret-id", first.Id);
        Assert.Equal(first.Generation, second.Generation);
        Assert.Equal("/security/secrets", first.Destination.Path);
        Assert.Equal(AttentionSensitivity.Restricted, first.Sensitivity);
        Assert.Contains(first.Correlations, correlation => correlation.Kind == "secret" && correlation.Value == "secret-id");
        Assert.DoesNotContain("credential-value", serialized);
        Assert.DoesNotContain("credential-description", serialized);
        Assert.DoesNotContain("payload-metadata", serialized);
        Assert.DoesNotContain("provider.api-key", serialized);
    }

    [Fact]
    public async Task ChangesGenerationWhenAConditionHasANewOccurrence()
    {
        var secret = Secret("secret-id", SecretStatus.Revoked, Now.AddDays(90));
        var recordStore = new FixedSecretPageStore([secret]);
        var contributor = CreateContributor(recordStore);
        var first = Assert.Single((await contributor.EvaluateAsync(Context(1))).Items);

        secret.UpdatedAt = Now.AddMinutes(1);
        var second = Assert.Single((await contributor.EvaluateAsync(Context(1))).Items);

        Assert.NotEqual(first.Generation, second.Generation);
    }

    [Fact]
    public async Task ReportsUnavailableWhenTenantContextOrThresholdIsInvalid()
    {
        var recordStore = new FixedSecretPageStore([]);
        var contributor = CreateContributor(recordStore);

        var noTenant = await contributor.EvaluateAsync(new(
            new(new ClaimsPrincipal(), null), new(1), new Dictionary<string, string>()));
        var invalidThreshold = await contributor.EvaluateAsync(Context(1, new Dictionary<string, string> { ["soonExpiringDays"] = "invalid" }));

        Assert.Equal(AttentionContributionStatus.Unavailable, noTenant.Status);
        Assert.Equal("SECRETS_ATTENTION_TENANT_UNAVAILABLE", noTenant.ErrorCode);
        Assert.Equal(AttentionContributionStatus.Unavailable, invalidThreshold.Status);
        Assert.Equal("SECRETS_ATTENTION_CONFIGURATION_INVALID", invalidThreshold.ErrorCode);
        Assert.Equal(0, recordStore.CallCount);
    }

    [Fact]
    public async Task Attention_is_unavailable_when_the_record_store_returns_another_tenants_secret()
    {
        var contributor = CreateContributor(new FixedSecretPageStore([Secret("wrong-tenant", SecretStatus.Revoked, Now, tenantId: "tenant-2")]));

        var result = await contributor.EvaluateAsync(Context(1));

        Assert.Equal(AttentionContributionStatus.Unavailable, result.Status);
        Assert.Equal("SECRETS_ATTENTION_TENANT_SCOPE_INVALID", result.ErrorCode);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task ConsumesOneDownstreamCallAndRequiresSecretsReadPermission()
    {
        var contributor = CreateContributor(new FixedSecretPageStore([]));

        await Assert.ThrowsAsync<AttentionBudgetExceededException>(async () => await contributor.EvaluateAsync(Context(0)));

        Assert.Equal("secrets", contributor.Descriptor.Id);
        Assert.Equal("secrets:read", contributor.Descriptor.RequiredPermission);
        var threshold = Assert.Single(contributor.Descriptor.Thresholds!);
        Assert.Equal("soonExpiringDays", threshold.Key);
        Assert.Equal("30", threshold.DefaultValue);
    }

    [Fact]
    public async Task Attention_stops_before_querying_the_store_when_a_restriction_is_missing()
    {
        var store = new FixedSecretPageStore([]);
        var inventory = new SecretInventoryScope([new RestrictedSecretName()], []);
        var contributor = new SecretsAttentionContributor(store, inventory, new FakeTimeProvider(Now));

        var result = await contributor.EvaluateAsync(Context(1));

        Assert.Equal(AttentionContributionStatus.Unavailable, result.Status);
        Assert.Equal("SECRETS_ATTENTION_VISIBILITY_UNAVAILABLE", result.ErrorCode);
        Assert.Empty(result.Items);
        Assert.Equal(0, store.CallCount);
    }

    [Fact]
    public async Task Attention_withholds_conditions_when_the_store_returns_a_hidden_name()
    {
        var store = new FixedSecretPageStore([Secret("hidden", SecretStatus.Revoked, Now)]);
        var visibility = new FixedSecretVisibility(SecretNameFilter.Except(["HIDDEN"]));
        var contributor = CreateContributor(store, visibility);

        var result = await contributor.EvaluateAsync(Context(1));

        Assert.Equal(AttentionContributionStatus.Unavailable, result.Status);
        Assert.Equal("SECRETS_ATTENTION_VISIBILITY_UNAVAILABLE", result.ErrorCode);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task Attention_counts_only_conditions_on_visible_secrets()
    {
        var store = new InMemorySecretRecordStore();
        Assert.True(await store.TryAddAsync(Secret("visible", SecretStatus.Revoked, Now)));
        for (var index = 0; index < SecretRecordStoreListRequest.MaximumTake; index++)
            Assert.True(await store.TryAddAsync(Secret($"hidden-{index:D3}", SecretStatus.Revoked, Now)));
        var visibility = new FixedSecretVisibility(SecretNameFilter.Only(["VISIBLE"]));
        var contributor = CreateContributor(store, visibility);

        var result = await contributor.EvaluateAsync(Context(1));

        Assert.Equal(1, result.TotalCount);
        Assert.Equal("secret:visible", Assert.Single(result.Items).Id);
        Assert.Equal("tenant-1", Assert.Single(visibility.Tenants));
    }

    private static SecretsAttentionContributor CreateContributor(ISecretRecordStore store, params ISecretNameVisibility[] policies) =>
        new(store, new SecretInventoryScope([], policies), new FakeTimeProvider(Now));

    private static AttentionContributorContext Context(int calls, IReadOnlyDictionary<string, string>? thresholds = null) => new(
        new(new ClaimsPrincipal(), "tenant-1"),
        new(calls),
        thresholds ?? new Dictionary<string, string> { ["soonExpiringDays"] = "30" });

    private static Secret Secret(
        string id,
        SecretStatus status,
        DateTimeOffset expiresAt,
        string value = "not-exposed",
        string tenantId = "tenant-1") => new()
    {
        Id = id,
        TenantId = tenantId,
        Name = id,
        DisplayName = $"Display {id}",
        Description = $"Description {id}",
        Status = status,
        CreatedAt = Now.AddDays(-60),
        UpdatedAt = status == SecretStatus.Revoked ? Now.AddHours(-1) : null,
        Versions =
        [
            new()
            {
                Version = 1,
                Status = status == SecretStatus.Revoked ? SecretStatus.Revoked : SecretStatus.Active,
                CreatedAt = Now.AddDays(-60),
                ExpiresAt = expiresAt,
                Payload = new() { Value = value }
            }
        ]
    };
}
