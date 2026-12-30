using System.Net;
using System.Text.Json;
using Elsa.Secrets.Tests.Support;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretsApiAuthorizationTests
{
    private const string ActiveSecretPath = $"/secrets/{SecretsCanaryHost.ActiveName}";

    public static IEnumerable<object[]> ReadAuthorizationCases() =>
    [
        ["anonymous", null!, HttpStatusCode.Unauthorized],
        ["missing", "denied", HttpStatusCode.Forbidden],
        ["adjacent", "delete", HttpStatusCode.Forbidden],
        ["exact", "read", HttpStatusCode.OK],
        ["write-does-not-imply-read", "write", HttpStatusCode.Forbidden],
        ["wildcard", "wildcard", HttpStatusCode.OK],
        ["untrusted", "untrusted", HttpStatusCode.Unauthorized],
        ["ambiguous", "two-readers", HttpStatusCode.Unauthorized],
        ["resource-denied", "resource-denied", HttpStatusCode.Forbidden]
    ];

    [Theory]
    [MemberData(nameof(ReadAuthorizationCases))]
    public async Task Read_authorization_matrix_is_explicit_and_fail_closed(
        string _, string? identity, HttpStatusCode expected)
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();

        using var response = await host.SendAsync(HttpMethod.Get, "/secrets", identity);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("POST", "/secrets", "write", "update-value", """{"name":"new.secret","value":"initial"}""", HttpStatusCode.Created)]
    [InlineData("PUT", ActiveSecretPath, "write", "update-value", """{"displayName":"Updated"}""", HttpStatusCode.OK)]
    [InlineData("POST", ActiveSecretPath + "/rotate", "update-value", "write", """{"value":"rotated"}""", HttpStatusCode.OK)]
    [InlineData("POST", ActiveSecretPath + "/revoke", "delete", "write", null, HttpStatusCode.OK)]
    [InlineData("DELETE", ActiveSecretPath, "delete", "read", null, HttpStatusCode.NoContent)]
    public async Task Lifecycle_actions_require_their_own_permission(
        string method, string path, string exactIdentity, string adjacentIdentity, string? body, HttpStatusCode expected)
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        var httpMethod = new HttpMethod(method);

        using var adjacent = await host.SendAsync(httpMethod, path, adjacentIdentity, body);
        Assert.Equal(HttpStatusCode.Forbidden, adjacent.StatusCode);

        using var exact = await host.SendAsync(httpMethod, path, exactIdentity, body);
        Assert.Equal(expected, exact.StatusCode);
    }

    [Fact]
    public async Task Testing_an_active_secret_requires_test_permission_and_reports_success()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        const string path = ActiveSecretPath + "/test";

        using var denied = await host.SendAsync(HttpMethod.Post, path, "delete");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        using var granted = await host.SendAsync(HttpMethod.Post, path, "test");
        Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
        using var result = JsonDocument.Parse(await granted.Content.ReadAsStringAsync());
        Assert.True(result.RootElement.GetProperty("succeeded").GetBoolean());
    }

    [Fact]
    public async Task Rejected_create_does_not_mutate_storage()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        const string marker = "authorization-rejected-marker";

        using var response = await host.SendAsync(
            HttpMethod.Post,
            "/secrets",
            "denied",
            JsonSerializer.Serialize(new { name = "authorization-rejected", value = marker }));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        using var read = await host.SendAsync(HttpMethod.Get, "/secrets/authorization-rejected", "read");
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/secrets", "read", null)]
    [InlineData("GET", ActiveSecretPath, "read", null)]
    [InlineData("POST", "/secrets", "write", "{}")]
    [InlineData("PUT", ActiveSecretPath, "write", "{}")]
    [InlineData("DELETE", ActiveSecretPath, "delete", null)]
    [InlineData("POST", ActiveSecretPath + "/rotate", "update-value", "{}")]
    [InlineData("POST", ActiveSecretPath + "/revoke", "delete", null)]
    [InlineData("POST", ActiveSecretPath + "/test", "test", null)]
    [InlineData("POST", "/secrets/picker", "read", "{}")]
    public async Task Tenant_operations_forbid_callers_with_permission_but_no_tenant(
        string method, string path, string permission, string? body)
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();

        using var response = await host.SendAsync(new HttpMethod(method), path, $"{permission}|no-tenant", body);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
