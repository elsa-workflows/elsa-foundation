using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Scopes;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretsApiReadContractTests
{
    [Fact]
    public async Task List_preserves_filters_paging_tenant_isolation_and_safe_metadata()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        const string marker = "read-contract-sensitive-value";

        using (var create = await host.SendAsync(
                   HttpMethod.Post,
                   "/secrets",
                   "write",
                   JsonContent.Create(new { name = "read-contract-secret", displayName = "Tenant A", value = marker, metadata = new { providerMarker = marker } })))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            await create.AssertDoesNotContainMarkersAsync(marker);
        }

        using var response = await host.SendAsync(
            HttpMethod.Get,
            "/secrets?search=read-contract&typeNames=text&typeNames=rsa-key&storeNames=encrypted&status=active&activeOnly=true&page=-1&pageSize=999",
            "read");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await response.AssertDoesNotContainMarkersAsync(marker);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = document.RootElement.GetProperty("items");
        Assert.Contains(items.EnumerateArray(), item => item.GetProperty("name").GetString() == "read-contract-secret");
        Assert.DoesNotContain(items.EnumerateArray(), item => item.TryGetProperty("value", out _));
        Assert.DoesNotContain(items.EnumerateArray(), item => item.TryGetProperty("configurationKey", out _));
    }

    [Fact]
    public async Task The_picker_reports_more_only_when_another_matching_secret_exists()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        for (var index = 0; index < 50; index++)
            await CreateAsync($"picker-batch-{index}");

        await CreateAsync("picker-batch-other-tenant", "write|tenant-beta");
        await CreateAsync("picker-extra");
        await AssertPageAsync("picker-batch-", hasMore: false);
        await AssertPageAsync("picker-", hasMore: true);

        using var deleted = await host.SendAsync(HttpMethod.Delete, "/secrets/picker-extra", "delete");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await AssertPageAsync("picker-", hasMore: false);

        async Task CreateAsync(string name, string permission = "write")
        {
            using var created = await host.SendAsync(HttpMethod.Post, "/secrets", permission,
                JsonContent.Create(new { name, value = "test-value" }));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        async Task AssertPageAsync(string search, bool hasMore)
        {
            using var response = await host.SendAsync(HttpMethod.Post, "/secrets/picker", "read",
                JsonContent.Create(new { search, activeOnly = true }));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var page = document.RootElement;
            Assert.Equal(50, page.GetProperty("items").GetArrayLength());
            Assert.Equal(hasMore, page.GetProperty("hasMore").GetBoolean());
            Assert.False(page.TryGetProperty("totalCount", out _));
        }
    }

    [Fact]
    public async Task Get_and_picker_are_tenant_scoped_and_deleted_records_are_not_discoverable()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        const string name = "same-name-read-contract";

        using (var createA = await host.SendAsync(
                   HttpMethod.Post,
                   "/secrets",
                   "write",
                   JsonContent.Create(new { name, displayName = "Tenant A secret", value = "tenant-a-value" })))
            Assert.Equal(HttpStatusCode.Created, createA.StatusCode);

        using (var createB = await host.SendAsync(
                   HttpMethod.Post,
                   "/secrets",
                   "write|tenant-beta",
                   JsonContent.Create(new { name, displayName = "Tenant B secret", value = "tenant-b-value" })))
            Assert.Equal(HttpStatusCode.Created, createB.StatusCode);

        using var getA = await host.SendAsync(HttpMethod.Get, $"/secrets/{name}", "read");
        using var getB = await host.SendAsync(HttpMethod.Get, $"/secrets/{name}", "read|tenant-beta");
        Assert.Equal(HttpStatusCode.OK, getA.StatusCode);
        Assert.Equal(HttpStatusCode.OK, getB.StatusCode);

        using var aDocument = JsonDocument.Parse(await getA.Content.ReadAsStringAsync());
        using var bDocument = JsonDocument.Parse(await getB.Content.ReadAsStringAsync());
        Assert.Equal("Tenant A secret", aDocument.RootElement.GetProperty("displayName").GetString());
        Assert.Equal("Tenant B secret", bDocument.RootElement.GetProperty("displayName").GetString());
        Assert.NotEqual(
            aDocument.RootElement.GetProperty("tenantId").GetString(),
            bDocument.RootElement.GetProperty("tenantId").GetString());

        using var picker = await host.SendAsync(
            HttpMethod.Post,
            "/secrets/picker",
            "read",
            JsonContent.Create(new { search = name, typeNames = new[] { "text" }, storeNames = new[] { "encrypted" }, activeOnly = true }));
        Assert.Equal(HttpStatusCode.OK, picker.StatusCode);
        using var pickerDocument = JsonDocument.Parse(await picker.Content.ReadAsStringAsync());
        Assert.True(pickerDocument.RootElement.GetProperty("canCreateInline").GetBoolean());
        Assert.All(pickerDocument.RootElement.GetProperty("items").EnumerateArray(), item =>
            Assert.Equal(SecretsCanaryHost.AlphaTenant, item.GetProperty("tenantId").GetString()));

        using (var delete = await host.SendAsync(HttpMethod.Delete, $"/secrets/{name}", "delete"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        using var missing = await host.SendAsync(HttpMethod.Get, $"/secrets/{name}", "read");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Descriptors_are_read_authorized_but_do_not_require_a_tenant_claim()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();

        using var response = await host.SendAsync(HttpMethod.Get, "/secrets/descriptors", "read|no-tenant");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.NotEmpty(document.RootElement.GetProperty("types").EnumerateArray());
        await AssertStudioStoreCapabilitiesAsync(document.RootElement.GetProperty("stores"));
        Assert.Empty(document.RootElement.GetProperty("scopes").EnumerateArray());

        using var forbidden = await host.SendAsync(HttpMethod.Get, "/secrets/descriptors", "write|no-tenant");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task Descriptors_include_sorted_module_scope_suggestions_and_contributor_context()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync(services =>
        {
            services.AddSingleton<ISecretScopeProvider, WorkflowScopeProvider>();
            services.AddSingleton<ISecretScopeProvider, ConnectionsScopeProvider>();
        });

        using var response = await host.SendAsync(HttpMethod.Get, "/secrets/descriptors", "read|no-tenant");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var scopes = document.RootElement.GetProperty("scopes").EnumerateArray().ToArray();
        Assert.Equal(["connections", "Workflow"], scopes.Select(scope => scope.GetProperty("name").GetString()));
        Assert.Equal("Connections", scopes[0].GetProperty("displayName").GetString());
        Assert.Equal(JsonValueKind.Null, scopes[0].GetProperty("source").ValueKind);
        Assert.Equal("Workflow secrets", scopes[1].GetProperty("description").GetString());
        Assert.Equal("Workflows", scopes[1].GetProperty("source").GetString());
    }

    [Fact]
    public async Task Create_preserves_an_unregistered_custom_scope_when_the_catalog_is_empty()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        const string scope = "My.CustomScope";

        using var create = await host.SendAsync(
            HttpMethod.Post,
            "/secrets",
            "write",
            JsonContent.Create(new { name = "custom-scope-secret", value = "custom-scope-value", scope }));

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var document = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        Assert.Equal(scope, document.RootElement.GetProperty("scope").GetString());
    }

    [Fact]
    public async Task Scope_catalog_does_not_change_runtime_matching_or_existing_custom_and_unset_scopes()
    {
        var recordStore = new InMemorySecretRecordStore();

        await using (var contributedHost = await SecretsCanaryHost.StartMigratedAsync(services =>
                     {
                         services.AddSingleton<ISecretRecordStore>(recordStore);
                         services.AddSingleton<ISecretScopeProvider, ConnectionsScopeProvider>();
                     }))
        {
            await CreateSecretAsync(contributedHost, "contributed-scope-secret", "contributed-value", "connections");
            await CreateSecretAsync(contributedHost, "custom-scope-secret", "custom-value", "Legacy.TaskRunner");
            await CreateSecretAsync(contributedHost, "unset-scope-secret", "unset-value", scope: null);

            var matching = await ResolveAsync(contributedHost, "contributed-scope-secret", "CONNECTIONS");
            Assert.True(matching.Succeeded);
            Assert.Equal("contributed-value", matching.Value);

            var mismatch = await ResolveAsync(contributedHost, "contributed-scope-secret", "different-scope");
            Assert.False(mismatch.Succeeded);
            Assert.Equal(SecretResolutionFailureCode.ScopeMismatch, mismatch.FailureCode);
        }

        await using var providerRemovedHost = await SecretsCanaryHost.StartMigratedAsync(services => services.AddSingleton<ISecretRecordStore>(recordStore));

        Assert.Empty(providerRemovedHost.Services.GetRequiredService<SecretScopeRegistry>().List());

        var contributedScopeStillResolves = await ResolveAsync(providerRemovedHost, "contributed-scope-secret", "connections");
        Assert.True(contributedScopeStillResolves.Succeeded);
        Assert.Equal("contributed-value", contributedScopeStillResolves.Value);

        var customScopeStillResolves = await ResolveAsync(providerRemovedHost, "custom-scope-secret", "Legacy.TaskRunner");
        Assert.True(customScopeStillResolves.Succeeded);
        Assert.Equal("custom-value", customScopeStillResolves.Value);

        var unsetScopeStillResolves = await ResolveAsync(providerRemovedHost, "unset-scope-secret", scope: null);
        Assert.True(unsetScopeStillResolves.Succeeded);
        Assert.Equal("unset-value", unsetScopeStillResolves.Value);
    }

    [Fact]
    public async Task List_and_get_preserve_singular_filters_and_lifecycle_visibility()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();

        using var revokedList = await host.SendAsync(
            HttpMethod.Get,
            "/secrets?typeName=text&storeName=encrypted&status=revoked&page=0&pageSize=1",
            "read");
        Assert.Equal(HttpStatusCode.OK, revokedList.StatusCode);
        using var revokedDocument = JsonDocument.Parse(await revokedList.Content.ReadAsStringAsync());
        Assert.Contains(
            revokedDocument.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("name").GetString() == "revoked.secret");

        using var expired = await host.SendAsync(HttpMethod.Get, "/secrets/expired.secret", "read");
        Assert.Equal(HttpStatusCode.OK, expired.StatusCode);
        using var expiredDocument = JsonDocument.Parse(await expired.Content.ReadAsStringAsync());
        Assert.Equal("active", expiredDocument.RootElement.GetProperty("status").GetString());

        using var activeOnly = await host.SendAsync(
            HttpMethod.Get,
            "/secrets?search=expired.secret&activeOnly=true",
            "read");
        using var activeOnlyDocument = JsonDocument.Parse(await activeOnly.Content.ReadAsStringAsync());
        Assert.Empty(activeOnlyDocument.RootElement.GetProperty("items").EnumerateArray());

        using var deleted = await host.SendAsync(HttpMethod.Get, "/secrets/deleted.secret", "read");
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
    }

    private static async Task AssertStudioStoreCapabilitiesAsync(JsonElement stores)
    {
        Assert.NotEmpty(stores.EnumerateArray());
        var fixture = Path.Combine(AppContext.BaseDirectory, "storeDescriptors.json");
        using var studio = JsonDocument.Parse(await File.ReadAllTextAsync(fixture));

        foreach (var descriptor in studio.RootElement.EnumerateObject())
        {
            var name = descriptor.Value.GetProperty("name").GetString();
            var store = Assert.Single(stores.EnumerateArray(), item => item.GetProperty("name").GetString() == name);
            Assert.Equal(
                descriptor.Value.GetProperty("capabilities").GetString(),
                store.GetProperty("capabilities").GetString());
        }
    }

    private static async Task CreateSecretAsync(SecretsCanaryHost host, string name, string value, string? scope)
    {
        var request = new Dictionary<string, object?>
        {
            ["name"] = name,
            ["value"] = value
        };
        if (scope is not null)
            request["scope"] = scope;

        using var response = await host.SendAsync(
            HttpMethod.Post,
            "/secrets",
            "write",
            JsonContent.Create(request));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<ResolvedSecret> ResolveAsync(SecretsCanaryHost host, string name, string? scope)
    {
        await using var requestScope = host.Services.CreateAsyncScope();
        var resolver = requestScope.ServiceProvider.GetRequiredService<ISecretValueResolver>();
        return await resolver.ResolveAsync(
            SecretsCanaryHost.AlphaTenant,
            new SecretReference(name, SecretTypeNames.Text, scope));
    }

    private sealed class ConnectionsScopeProvider : ISecretScopeProvider
    {
        public IEnumerable<SecretScopeDescriptor> GetScopes() =>
        [
            new("connections", "Connections", "Connection credentials")
        ];
    }

    private sealed class WorkflowScopeProvider : ISecretScopeProvider
    {
        public IEnumerable<SecretScopeDescriptor> GetScopes() =>
        [
            new("Workflow", "Workflow", "Workflow secrets", "Workflows")
        ];
    }
}
