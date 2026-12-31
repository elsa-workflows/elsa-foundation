using System.Net;
using System.Text.Json;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Management.List;
using Elsa.Secrets.Tests.Support;
using Elsa.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretInventoryVisibilityTests
{
    [Theory]
    [InlineData("GET", "/secrets", null)]
    [InlineData("POST", "/secrets/picker", "{}")]
    public async Task A_restrictive_handler_without_a_filter_is_reported_at_startup_and_refuses_browsing(
        string verb, string route, string? body)
    {
        var logger = new RecordingLogger<SecretsStartupValidator>();
        await using var host = await SecretsCanaryHost.StartMigratedAsync(services =>
        {
            services.AddSingleton<ILogger<SecretsStartupValidator>>(logger);
            services.AddScoped<IPermissionResourceHandler, RestrictedSecretName>();
        });

        var warning = Assert.Single(logger.Warnings);
        Assert.Equal(typeof(RestrictedSecretName).FullName, warning.Fields["Handler"]);
        Assert.Equal(nameof(ISecretNameVisibility), warning.Fields["Policy"]);

        using var response = await host.SendAsync(new HttpMethod(verb), route, "read", body);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("totalCount", text);
        Assert.DoesNotContain(SecretsCanaryHost.ActiveName, text);
    }

    [Fact]
    public async Task One_name_scope_limits_list_counts_picker_items_and_search_results()
    {
        var visibility = new FixedSecretVisibility(SecretNameFilter.Only(["CONFIGURATION.SECRET"]));
        var logger = new RecordingLogger<SecretsStartupValidator>();
        await using var host = await SecretsCanaryHost.StartMigratedAsync(services =>
        {
            services.AddSingleton<ILogger<SecretsStartupValidator>>(logger);
            services.AddScoped<IPermissionResourceHandler, RestrictedSecretName>();
            services.AddScoped<ISecretNameVisibility>(_ => visibility);
        });
        Assert.Empty(logger.Warnings);

        using var first = await ReadAsync(HttpMethod.Get, "/secrets?pageSize=1");
        Assert.Equal(1, first.RootElement.GetProperty("totalCount").GetInt64());
        AssertOnlyConfiguration(first);
        using var second = await ReadAsync(HttpMethod.Get, "/secrets?pageSize=1&page=1");
        Assert.Equal(1, second.RootElement.GetProperty("totalCount").GetInt64());
        Assert.Empty(second.RootElement.GetProperty("items").EnumerateArray());
        using var hidden = await ReadAsync(HttpMethod.Get, "/secrets?search=shared");
        Assert.Equal(0, hidden.RootElement.GetProperty("totalCount").GetInt64());
        Assert.Empty(hidden.RootElement.GetProperty("items").EnumerateArray());
        using var picker = await ReadAsync(HttpMethod.Post, "/secrets/picker", "{}");
        AssertOnlyConfiguration(picker);
        Assert.Equal(Enumerable.Repeat(SecretsCanaryHost.AlphaTenant, 4), visibility.Tenants);

        static void AssertOnlyConfiguration(JsonDocument document) =>
            Assert.Equal("configuration.secret", Assert.Single(document.RootElement.GetProperty("items").EnumerateArray()).GetProperty("name").GetString());

        async Task<JsonDocument> ReadAsync(HttpMethod method, string path, string? request = null)
        {
            using var response = await host.SendAsync(method, path, "read", request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        }
    }

    [Theory]
    [InlineData("tenant", "hidden")]
    [InlineData("other-tenant", "visible")]
    public async Task A_page_outside_the_requested_scope_is_rejected_in_full(string tenantId, string name)
    {
        var store = new FixedSecretPageStore([new Secret { Id = "record", TenantId = tenantId, Name = name }]);
        var visibility = new FixedSecretVisibility(SecretNameFilter.Only(["visible"]));
        var list = new ListSecrets(store, new SecretInventoryScope([], [visibility]), new FakeTimeProvider());

        await Assert.ThrowsAsync<SecretInventoryUnavailableException>(async () =>
            await list.HandleAsync("tenant", new SecretQuery(), CancellationToken.None));
    }

    [Fact]
    public async Task A_filtered_page_cannot_report_more_live_records_than_the_selected_names()
    {
        var store = new FixedSecretPageStore([
            new Secret { Id = "first", TenantId = "tenant", Name = "visible" },
            new Secret { Id = "second", TenantId = "tenant", Name = "hidden" }
        ]);
        var visibility = new FixedSecretVisibility(SecretNameFilter.Only(["visible"]));
        var list = new ListSecrets(store, new SecretInventoryScope([], [visibility]), new FakeTimeProvider());

        await Assert.ThrowsAsync<SecretInventoryUnavailableException>(async () =>
            await list.HandleAsync("tenant", new SecretQuery(PageSize: 1), CancellationToken.None));
    }

    [Fact]
    public async Task A_filter_does_not_grant_the_read_permission()
    {
        var visibility = new FixedSecretVisibility(SecretNameFilter.All);
        await using var host = await SecretsCanaryHost.StartMigratedAsync(services =>
            services.AddScoped<ISecretNameVisibility>(_ => visibility));

        using var response = await host.SendAsync(HttpMethod.Get, "/secrets", "write");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(visibility.Tenants);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Startup_rejects_two_visibility_policies_even_without_logging(bool withLogger)
    {
        var services = new ServiceCollection().AddSecrets();
        services.AddScoped<ISecretNameVisibility>(_ => new FixedSecretVisibility(SecretNameFilter.All));
        services.AddScoped<ISecretNameVisibility>(_ => new FixedSecretVisibility(SecretNameFilter.Only([])));
        if (withLogger)
            services.AddSingleton<ILogger<SecretsStartupValidator>>(new RecordingLogger<SecretsStartupValidator>());
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var validator = provider.GetRequiredService<SecretsStartupValidator>();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => validator.StartAsync(CancellationToken.None));
        Assert.Contains(nameof(ISecretNameVisibility), error.Message);
    }
}
