using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretsApiDisclosureTests
{
    [Fact]
    public async Task Creating_a_secret_over_HTTP_cannot_assign_ownership_or_schedule_a_managed_write()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        const string name = "ordinary.name";
        var request = new
        {
            name,
            value = "ordinary-value",
            ownerId = "client-supplied-owner",
            pendingWrite = new { targetName = "another.name", ownerVersion = 1 }
        };

        using var response = await host.SendAsync(HttpMethod.Post, "/secrets", "write", JsonContent.Create(request));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ISecretRecordStore>();
        var saved = await store.FindAsync(SecretsCanaryHost.AlphaTenant, name);
        Assert.NotNull(saved);
        Assert.Null(saved.OwnerId);
        Assert.Null(saved.PendingWrite);
    }

    [Fact]
    public async Task Reading_a_managed_secret_does_not_disclose_its_owner_or_pending_destination()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ISecretRecordStore>();
        var secret = new Secret
        {
            Id = "managed-test",
            TenantId = SecretsCanaryHost.AlphaTenant,
            Name = "managed.name",
            OwnerId = "private-owner",
            PendingWrite = new PendingSecretWrite("private.destination", null, null, 1)
        };
        Assert.True(await store.TryAddAsync(secret));

        using var response = await host.SendAsync(HttpMethod.Get, $"/secrets/{secret.Name}", "read");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await response.AssertDoesNotContainMarkersAsync("ownerId", "revision", "pendingWrite", "private-owner", "private.destination");
    }

    [Fact]
    public async Task Create_and_rotate_never_echo_sensitive_value_configuration_or_provider_markers()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        const string valueMarker = "disclosure-value-marker";
        const string configurationMarker = "disclosure:configuration:marker";
        const string providerMarker = "disclosure-provider-marker";

        using var create = await host.SendAsync(
            HttpMethod.Post,
            "/secrets",
            "write",
            JsonSerializer.Serialize(new { name = "disclosure-secret", value = valueMarker, configurationKey = configurationMarker, metadata = new { provider = providerMarker } }));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        await create.AssertDoesNotContainMarkersAsync(valueMarker, configurationMarker, providerMarker);

        using var rotate = await host.SendAsync(
            HttpMethod.Post,
            "/secrets/disclosure-secret/rotate",
            "update-value",
            JsonSerializer.Serialize(new { value = valueMarker + "-rotated", configurationKey = configurationMarker + "-rotated", metadata = new { provider = providerMarker } }));
        Assert.Equal(HttpStatusCode.OK, rotate.StatusCode);
        await rotate.AssertDoesNotContainMarkersAsync(valueMarker, configurationMarker, providerMarker);

        using var get = await host.SendAsync(HttpMethod.Get, "/secrets/disclosure-secret", "read");
        await get.AssertDoesNotContainMarkersAsync(valueMarker, configurationMarker, providerMarker);
        using var document = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
        Assert.False(document.RootElement.TryGetProperty("value", out _));
        Assert.False(document.RootElement.TryGetProperty("configurationKey", out _));
        Assert.False(document.RootElement.TryGetProperty("payload", out _));
    }

    [Fact]
    public async Task Problem_details_headers_and_openapi_projection_do_not_disclose_sensitive_markers()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        const string valueMarker = "disclosure-error-value";
        const string configurationMarker = "disclosure:error:configuration";
        const string providerMarker = "disclosure-error-provider";

        var body = JsonSerializer.Serialize(new
        {
            name = "duplicate-disclosure",
            value = valueMarker,
            configurationKey = configurationMarker,
            metadata = new { provider = providerMarker }
        });

        using var duplicate = await host.SendAsync(HttpMethod.Post, "/secrets", "write", body);
        Assert.Equal(HttpStatusCode.Created, duplicate.StatusCode);

        using var rejected = await host.SendAsync(HttpMethod.Post, "/secrets", "write", body);
        Assert.True((int)rejected.StatusCode >= 400);
        await rejected.AssertDoesNotContainMarkersAsync(valueMarker, configurationMarker, providerMarker);

        var openApi = await host.GetCurrentOpenApiDocumentAsync();
        Assert.DoesNotContain(valueMarker, openApi, StringComparison.Ordinal);
        Assert.DoesNotContain(configurationMarker, openApi, StringComparison.Ordinal);
        Assert.DoesNotContain(providerMarker, openApi, StringComparison.Ordinal);
        Assert.DoesNotContain("protectedPayload", openApi, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Test_result_is_safe_and_never_contains_a_resolved_value()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();

        using var test = await host.SendAsync(HttpMethod.Post, "/secrets/revoked.secret/test", "test|tenant-alpha");
        Assert.Equal(HttpStatusCode.OK, test.StatusCode);
        var body = await test.Content.ReadAsStringAsync();
        Assert.Contains("succeeded", body, StringComparison.Ordinal);
        Assert.DoesNotContain("value", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("payload", body, StringComparison.OrdinalIgnoreCase);
    }
}
