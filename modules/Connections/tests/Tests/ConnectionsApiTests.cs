using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.OAuth;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Management.Update;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Secrets;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Connections.Tests;

public sealed class ConnectionsApiTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [Theory]
    [InlineData("Backend API")]
    [InlineData("api/key")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Create_InvalidName_ReturnsFieldError_AndAllowsCorrection(string name)
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        using var rejected = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody(name, "invalid-name-secret-sentinel")));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var payload = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(payload.GetProperty("errors").GetProperty("name")[0].GetString()));
        Assert.DoesNotContain("invalid-name-secret-sentinel", await rejected.Content.ReadAsStringAsync());

        using var corrected = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("  Backend.API-1_test  ")));
        Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);
        var metadata = await corrected.Content.ReadFromJsonAsync<ConnectionMetadata>(Json);
        Assert.Equal("backend.api-1_test", metadata!.Name);
        Assert.False(string.IsNullOrWhiteSpace(metadata.IncarnationId));
        Assert.True(metadata.Version > 0);
    }

    [Fact]
    public async Task Create_MapsUnknownOwnerTo400_AndDuplicateNameTo409()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();

        using var badOwner = await client.SendAsync(Authed(HttpMethod.Post, "/connections", new
        {
            name = "bad-owner",
            typeName = "http",
            authScheme = "bearer",
            owner = "user",
            settings = new { allowedHosts = "api.example" },
            secretFields = new { token = new { value = "tok" } }
        }));
        Assert.Equal(HttpStatusCode.BadRequest, badOwner.StatusCode);

        using var missingSecret = await client.SendAsync(Authed(HttpMethod.Post, "/connections", new
        {
            name = "missing-secret",
            typeName = "http",
            authScheme = "bearer",
            settings = new { allowedHosts = "api.example" },
            secretFields = new { token = new { sourceKind = "secret", existingSecretName = "missing-token" } }
        }));
        Assert.Equal(HttpStatusCode.BadRequest, missingSecret.StatusCode);
        Assert.DoesNotContain("value", await missingSecret.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("dup")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var duplicate = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("dup")));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [Fact]
    public async Task Update_MapsACredentialWriteFailureTo500WithoutLeakingTheStoreFailure_AlsoWhenTheDatabaseIsAway()
    {
        var body = await UpdateFailingWithAsync(name => new ConnectionCredentialWriteException(
            name,
            ["token"],
            $"Connection '{name}' credential(s) 'token' were not written. Its other changes were saved.",
            new TimeoutException("No answer from db-host-1")));

        Assert.Contains("token", body);
        Assert.DoesNotContain("db-host-1", body);
    }

    [Fact]
    public async Task Update_MapsAStoreFailureBeforeTheSaveTo500WithoutLeakingTheStoreFailure()
    {
        var body = await UpdateFailingWithAsync(name => new ConnectionStoreException(
            name,
            $"Connection '{name}' may not have been updated: the connection or secret store failed before the change was confirmed saved. Retry; if the retry reports a credential secret name as taken, use a different connection name or bind an existing secret.",
            new IOException("Connection refused by db-host-1")));

        Assert.Contains("may not have been updated", body);
        Assert.DoesNotContain("db-host-1", body);
    }

    [Fact]
    public async Task A_failed_list_preserves_the_cause_without_naming_a_single_connection()
    {
        var outage = new IOException("private-db-host");
        await using var host = await StartWithFailingStoreAsync(_ => outage);
        await using var scope = host.Services.CreateAsyncScope();
        var operations = new ConnectionOperations(scope.ServiceProvider);

        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => operations.ListAsync("tenant-a"));

        Assert.Same(outage, failure.InnerException);
        Assert.Null(failure.ConnectionName);
    }

    [Theory]
    [InlineData("GET", "/connections/any")]
    [InlineData("GET", "/connections")]
    [InlineData("POST", "/connections/picker")]
    [InlineData("POST", "/connections/any/revoke")]
    [InlineData("POST", "/connections/any/test")]
    [InlineData("DELETE", "/connections/any")]
    public async Task Store_outages_return_a_safe_problem_without_provider_details(string method, string path)
    {
        await using var host = await StartWithFailingStoreAsync(_ => new IOException("Cannot contact private-db-host"));
        using var client = host.GetTestClient();
        using var request = Authed(new HttpMethod(method), path, path == "/connections/picker" ? new { } : null);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("store could not complete the operation", body);
        Assert.DoesNotContain("private-db-host", body);
    }

    private async Task<string> UpdateFailingWithAsync(Func<string, Exception> failure)
    {
        await using var host = await StartWithFailingStoreAsync(failure);
        using var client = host.GetTestClient();

        using var response = await client.SendAsync(Authed(HttpMethod.Put, "/connections/any", new { displayName = "Renamed" }));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static Task<WebApplication> StartWithFailingStoreAsync(Func<string, Exception> failure) =>
        StartHostAsync(configure: services =>
        {
            services.RemoveAll<IConnectionStore>();
            services.AddSingleton<IConnectionStore>(new FailingConnectionStore(failure));
        });

    [Fact]
    public async Task An_update_that_leaves_out_the_tags_keeps_them_and_an_empty_list_clears_them()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", new
        {
            name = "tagged",
            settings = new { allowedHosts = "api.example" },
            secretFields = new { token = new { value = "t" } },
            tags = new[] { "keep" }
        }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        Assert.Equal(["keep"], await TagsAfterUpdateAsync(new { displayName = "Renamed" }));
        Assert.Empty(await TagsAfterUpdateAsync(new { tags = Array.Empty<string>() }));

        async Task<string[]> TagsAfterUpdateAsync(object body)
        {
            using var updated = await client.SendAsync(Authed(HttpMethod.Put, "/connections/tagged", body));
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            using var connection = JsonDocument.Parse(await updated.Content.ReadAsStringAsync());
            return [.. connection.RootElement.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()!)];
        }
    }

    [Fact]
    public async Task Deleting_ignores_a_body()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("deleted")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var deleted = await client.SendAsync(Authed(HttpMethod.Delete, "/connections/deleted", new { }));

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Theory]
    [InlineData("settings")]
    [InlineData("tags")]
    [InlineData("secretFields")]
    public async Task Creating_with_null_for_a_collection_is_a_400(string property)
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        var body = new Dictionary<string, object?>
        {
            ["name"] = "null-collection",
            ["settings"] = new { allowedHosts = "api.example" },
            [property] = null
        };

        using var response = await client.SendAsync(Authed(HttpMethod.Post, "/connections", body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CreateOrUpdateNullEntries_Return400()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();

        using var nullCreateField = await client.SendAsync(Authed(HttpMethod.Post, "/connections", new
        {
            name = "null-create-field",
            typeName = "http",
            authScheme = "bearer",
            settings = new { allowedHosts = "api.example" },
            secretFields = new { token = (object?)null }
        }));
        Assert.Equal(HttpStatusCode.BadRequest, nullCreateField.StatusCode);

        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("null-update-field")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var nullUpdateField = await client.SendAsync(Authed(HttpMethod.Put, "/connections/null-update-field", new
        {
            secretFields = new { token = (object?)null }
        }));
        Assert.Equal(HttpStatusCode.BadRequest, nullUpdateField.StatusCode);
    }

    [Fact]
    public async Task OAuthAuthorize_WithoutIdentity_IsRefused()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/connections/any/oauth/authorize"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task OAuthAuthorize_ForADifferentTenant_IsRefused()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("tenant-bound")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var response = await client.SendAsync(Authed(
            HttpMethod.Post,
            "/connections/tenant-bound/oauth/authorize",
            tenantId: "tenant-b"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("relative/path")]
    [InlineData("/elsa")]
    [InlineData("ftp://app.example/elsa")]
    [InlineData("https://user@app.example/elsa")]
    [InlineData("https://@app.example/elsa")]
    public async Task The_redirect_uri_requires_an_HTTP_base_url_without_user_information(string? publicBaseUrl)
    {
        await using var host = await StartHostAsync(publicBaseUrl);
        using var client = host.GetTestClient();

        using var response = await client.SendAsync(Authed(HttpMethod.Get, "/connections/any/oauth-redirect-uri"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("PublicBaseUrl", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OAuthCallback_HandsTheHandlerWhatTheAuthorizationServerSent()
    {
        var handler = new RecordingCallbackHandler();
        await using var host = await StartHostAsync(configure: services => services.AddSingleton<IOAuthCallbackHandler>(handler));
        using var client = host.GetTestClient();

        using var response = await client.GetAsync($"{ConnectionsOptions.OAuthCallbackPath}?code=c&state=s&error=denied&error_description=No%20consent");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("""{"status":"refused","message":"No consent"}""", await response.Content.ReadAsStringAsync());
        Assert.Equal(new OAuthCallbackRequest("c", "s", "denied", "No consent"), handler.Request);
    }

    private sealed class RecordingCallbackHandler : IOAuthCallbackHandler
    {
        public OAuthCallbackRequest? Request { get; private set; }

        public ValueTask<OAuthCallbackResponse?> TryHandleAsync(OAuthCallbackRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return new(new OAuthCallbackResponse(StatusCodes.Status403Forbidden, "refused", request.ErrorDescription));
        }
    }

    [Fact]
    public async Task Test_ReturnsAFailedResultForARevokedConnection()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();

        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("revoked-one")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var revoked = await client.SendAsync(Authed(HttpMethod.Post, "/connections/revoked-one/revoke"));
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);

        using var tested = await client.SendAsync(Authed(HttpMethod.Post, "/connections/revoked-one/test"));
        Assert.Equal(HttpStatusCode.OK, tested.StatusCode);
        var result = await tested.Content.ReadFromJsonAsync<ConnectionTestResult>(Json);
        Assert.False(result!.Succeeded);
        Assert.Contains("Revoked", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Test_WithoutTestPermission_Returns403()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();

        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("needs-test")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var tested = await client.SendAsync(Authed(
            HttpMethod.Post,
            "/connections/needs-test/test",
            permissions: "connections:manage"));
        Assert.Equal(HttpStatusCode.Forbidden, tested.StatusCode);
        var body = await tested.Content.ReadAsStringAsync();
        Assert.DoesNotContain("succeeded", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Test_WithTestPermissionOnly_Succeeds()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();

        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("test-only")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var tested = await client.SendAsync(Authed(
            HttpMethod.Post,
            "/connections/test-only/test",
            permissions: "connections:test"));
        Assert.Equal(HttpStatusCode.OK, tested.StatusCode);
        var result = await tested.Content.ReadFromJsonAsync<ConnectionTestResult>(Json);
        Assert.True(result!.Succeeded);
    }

    public static TheoryData<string, string> ListingRoutes => new()
    {
        { "GET", "/connections" },
        { "GET", "/connections/descriptors" },
        { "GET", "/connections/listed" },
        { "POST", "/connections/picker" }
    };

    /// <summary>
    /// Listing connection metadata is implied by <c>workflows/design:read</c> (and so by <c>workflows/design:manage</c>)
    /// or by <c>connections:manage</c>, whose holder must see what they manage. The other connections rights and an
    /// unrelated grant do not imply it, and no listing carries a secret value.
    /// </summary>
    [Theory]
    [MemberData(nameof(ListingRoutes))]
    public async Task Listing_requires_workflow_design_read_or_connections_manage(string method, string route)
    {
        const string secretValue = "listed-canary-secret-value";
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("listed", secretValue)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        foreach (var (grant, expected) in new[]
        {
            ("workflows/design:read", HttpStatusCode.OK),
            ("workflows/design:manage", HttpStatusCode.OK),
            ("connections:manage", HttpStatusCode.OK),
            ("connections:bind-secret,connections:test", HttpStatusCode.Forbidden),
            ("workflows/runtime:read", HttpStatusCode.Forbidden)
        })
        {
            using var response = await client.SendAsync(Authed(new HttpMethod(method), route, method == "POST" ? new { } : null, grant));
            Assert.True(expected == response.StatusCode, $"'{grant}' on {method} {route} returned {(int)response.StatusCode}, not {(int)expected}.");
            Assert.DoesNotContain(secretValue, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    public static TheoryData<string, string, string> AdministrationRoutes => new()
    {
        { "POST", "/connections", "connections:manage" },
        { "PUT", "/connections/administered", "connections:manage" },
        { "POST", "/connections/administered/revoke", "connections:manage" },
        { "GET", "/connections/administered/oauth-redirect-uri", "connections:manage" },
        { "POST", "/connections/administered/test", "connections:test" },
        { "DELETE", "/connections/administered", "connections:manage" }
    };

    /// <summary>The connections admin rights are unchanged: each administration route still needs its own right, which no workflow design grant implies.</summary>
    [Theory]
    [MemberData(nameof(AdministrationRoutes))]
    public async Task Administration_still_requires_its_own_connections_right(string method, string route, string right)
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("administered")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        object? body = (method, route) switch
        {
            ("POST", "/connections") => BearerBody("created-by-an-administrator"),
            ("PUT", _) => new { displayName = "Renamed" },
            _ => null
        };

        using var designer = await client.SendAsync(Authed(new HttpMethod(method), route, body, "workflows/design:manage"));
        Assert.Equal(HttpStatusCode.Forbidden, designer.StatusCode);

        using var administrator = await client.SendAsync(Authed(new HttpMethod(method), route, body, right));
        Assert.True(administrator.IsSuccessStatusCode, $"'{right}' on {method} {route} returned {(int)administrator.StatusCode}.");
    }

    [Fact]
    public async Task Binding_an_existing_secret_still_requires_bind_secret()
    {
        await using var host = await StartHostAsync();
        await WithSecretsAsync(host, SecretAdministration.WritePermission, service =>
            service.CreateAsync("tenant-a", new CreateSecretRequest { Name = "existing-token", Value = "tok" }));

        using var client = host.GetTestClient();
        var body = new
        {
            name = "bound",
            typeName = "http",
            authScheme = "bearer",
            settings = new { allowedHosts = "api.example" },
            secretFields = new { token = new { sourceKind = "secret", existingSecretName = "existing-token" } }
        };

        using var refused = await client.SendAsync(Authed(HttpMethod.Post, "/connections", body, "connections:manage,workflows/design:manage"));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        using var bound = await client.SendAsync(Authed(HttpMethod.Post, "/connections", body, "connections:manage,connections:bind-secret"));
        Assert.Equal(HttpStatusCode.Created, bound.StatusCode);
    }

    [Fact]
    public async Task CreateAndUpdate_RejectCredentialsInSettingsWith400ThatNeverEchoesTheValue()
    {
        // #3138: settings are listed unredacted to design readers, so an undeclared key and a URL with user info are both 400s.
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();

        using var undeclared = await client.SendAsync(Authed(HttpMethod.Post, "/connections", new
        {
            name = "undeclared-key",
            typeName = "http",
            authScheme = "bearer",
            settings = new { allowedHosts = "api.example", token = "api-undeclared-secret-sentinel" },
            secretFields = new { token = new { value = "tok" } }
        }));
        Assert.Equal(HttpStatusCode.BadRequest, undeclared.StatusCode);
        var undeclaredBody = await undeclared.Content.ReadAsStringAsync();
        Assert.Contains("'token'", JsonDocument.Parse(undeclaredBody).RootElement.GetProperty("errors").GetProperty("generalErrors")[0].GetString());
        Assert.DoesNotContain("api-undeclared-secret-sentinel", undeclaredBody);

        using var userInfo = await client.SendAsync(Authed(HttpMethod.Post, "/connections", new
        {
            name = "url-credentials",
            typeName = "http",
            authScheme = "bearer",
            settings = new { baseUrl = "https://alice:api-url-secret-sentinel@api.example/" },
            secretFields = new { token = new { value = "tok" } }
        }));
        Assert.Equal(HttpStatusCode.BadRequest, userInfo.StatusCode);
        var userInfoBody = await userInfo.Content.ReadAsStringAsync();
        Assert.Contains("'baseUrl'", JsonDocument.Parse(userInfoBody).RootElement.GetProperty("errors").GetProperty("generalErrors")[0].GetString());
        Assert.DoesNotContain("api-url-secret-sentinel", userInfoBody);

        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("declared-only")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var update = await client.SendAsync(Authed(HttpMethod.Put, "/connections/declared-only", new
        {
            settings = new { allowedHosts = "api.example", password = "api-update-secret-sentinel" }
        }));
        Assert.Equal(HttpStatusCode.BadRequest, update.StatusCode);
        Assert.DoesNotContain("api-update-secret-sentinel", await update.Content.ReadAsStringAsync());

        using var fetched = await client.SendAsync(Authed(HttpMethod.Get, "/connections/declared-only"));
        var metadata = await fetched.Content.ReadFromJsonAsync<ConnectionMetadata>(Json);
        Assert.False(metadata!.Settings.ContainsKey("password"));
    }

    [Fact]
    public async Task Managing_a_connection_does_not_grant_general_secret_access()
    {
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("limited"), "connections:manage"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var rotated = await client.SendAsync(Authed(HttpMethod.Put, "/connections/limited",
            new { secretFields = new { token = new { value = "new-value" } } }, "connections:manage"));
        Assert.True(rotated.IsSuccessStatusCode);
        await WithSecretsAsync(host, "connections:manage,connections:bind-secret", async service =>
        {
            const string name = "connection:limited:token";
            await Assert.ThrowsAsync<PermissionDeniedException>(() => service.FindAsync("tenant-a", name));
            await Assert.ThrowsAsync<PermissionDeniedException>(() => service.DeleteAsync("tenant-a", name));
            await Assert.ThrowsAsync<PermissionDeniedException>(() =>
                service.CreateAsync("tenant-a", new CreateSecretRequest { Name = "unrelated", Value = "other" }));
        });
        await WithSecretsAsync(host, SecretAdministration.ReadPermission, async service =>
            Assert.Equal(2, (await service.FindAsync("tenant-a", "connection:limited:token"))!.CurrentVersion));
    }

    [Fact]
    public async Task A_reused_name_and_matching_tags_do_not_transfer_ownership()
    {
        const string name = "connection:reused:token";
        await using var host = await StartHostAsync();
        using var client = host.GetTestClient();
        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("reused"), "connections:manage"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        string? successorId = null;
        await WithSecretsAsync(host, "secrets:delete,secrets:write", async service =>
        {
            Assert.True(await service.DeleteAsync("tenant-a", name));
            successorId = (await service.CreateAsync("tenant-a", new CreateSecretRequest
            {
                Name = name, Value = "successor", Tags = ["owned-by-connection", "reused"]
            })).Id;
        });

        using var update = await client.SendAsync(Authed(HttpMethod.Put, "/connections/reused",
            new { secretFields = new { token = new { value = "new-value" } } }, "connections:manage"));
        Assert.Equal(HttpStatusCode.BadRequest, update.StatusCode);
        var link = new { secretFields = new { token = new { existingSecretName = name } } };
        using var unauthorized = await client.SendAsync(Authed(HttpMethod.Put, "/connections/reused", link, "connections:manage"));
        Assert.Equal(HttpStatusCode.Forbidden, unauthorized.StatusCode);
        using var authorized = await client.SendAsync(Authed(HttpMethod.Put, "/connections/reused", link, "connections:manage,connections:bind-secret"));
        Assert.True(authorized.IsSuccessStatusCode);

        using var deleted = await client.SendAsync(Authed(HttpMethod.Delete, "/connections/reused", null, "connections:manage"));
        Assert.True(deleted.IsSuccessStatusCode);

        await WithSecretsAsync(host, SecretAdministration.ReadPermission, async service =>
        {
            var current = await service.FindAsync("tenant-a", name);
            Assert.Equal(successorId, current!.Id);
            Assert.Equal(SecretStatus.Active, current.Status);
            Assert.Equal(1, current.CurrentVersion);
        });
    }

    [Fact]
    public async Task A_resource_veto_still_prevents_creation_with_manage_permission()
    {
        await using var host = await StartHostAsync(configure: services => services.AddSingleton<IPermissionResourceHandler, DenyTokenWrite>());
        using var client = host.GetTestClient();
        using var created = await client.SendAsync(Authed(HttpMethod.Post, "/connections", BearerBody("veto"), "connections:manage"));
        Assert.Equal(HttpStatusCode.Forbidden, created.StatusCode);
        await WithSecretsAsync(host, SecretAdministration.ReadPermission, async service =>
            Assert.Null(await service.FindAsync("tenant-a", "connection:veto:token")));
        using var lookup = await client.SendAsync(Authed(HttpMethod.Get, "/connections/veto"));
        Assert.Equal(HttpStatusCode.NotFound, lookup.StatusCode);
    }

    private sealed class DenyTokenWrite : IPermissionResourceHandler
    {
        public ValueTask<PermissionEvaluationResult?> EvaluateAsync(PermissionEvaluationContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult<PermissionEvaluationResult?>(context.Permission == PermissionKey.NormalizeRequirement(SecretAdministration.WritePermission)
                && context.Resource is "connection:veto:token"
                ? PermissionEvaluationResult.Denied()
                : null);
    }

    private static async Task WithSecretsAsync(WebApplication host, string permissions, Func<ISecretAdministration, Task> action)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var originalContext = accessor.HttpContext;
        try
        {
            accessor.HttpContext = new DefaultHttpContext { User = Principal(permissions.Split(','), "tenant-a") };
            await action(scope.ServiceProvider.GetRequiredService<ISecretAdministration>());
        }
        finally
        {
            accessor.HttpContext = originalContext;
        }
    }

    private static ClaimsPrincipal Principal(IEnumerable<string> permissions, string tenantId)
    {
        var claims = permissions.Select(permission => new Claim(IdentityClaimTypes.Permission, permission))
            .Append(new Claim(IdentityClaimTypes.Normalized, "v1"))
            .Append(new Claim(IdentityClaimTypes.Provider, "test"))
            .Append(new Claim(IdentityClaimTypes.TenantId, tenantId));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, HeaderAuthenticationHandler.SchemeName));
    }

    private static object BearerBody(string name, string token = "tok") => new
    {
        name,
        typeName = "http",
        authScheme = "bearer",
        settings = new { allowedHosts = "api.example" },
        secretFields = new { token = new { value = token } }
    };

    private static HttpRequestMessage Authed(HttpMethod method, string path, object? body = null, string? permissions = null, string? tenantId = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Test-Identity", "admin");
        if (!string.IsNullOrWhiteSpace(permissions))
            request.Headers.Add("X-Test-Permissions", permissions);
        if (!string.IsNullOrWhiteSpace(tenantId))
            request.Headers.Add("X-Test-Tenant", tenantId);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return request;
    }

    private static async Task<WebApplication> StartHostAsync(string? publicBaseUrl = "https://studio.example", Action<IServiceCollection>? configure = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Elsa:Secrets:EncryptionKey"] = "connections-api-tests-encryption-key",
                ["Elsa:Connections:PublicBaseUrl"] = publicBaseUrl
            })
            .Build();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IConfiguration>(configuration);
        builder.Services.AddAuthentication(HeaderAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthenticationHandler>(HeaderAuthenticationHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddFoundationIdentityAbstractions(options =>
            options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal)
            {
                HeaderAuthenticationHandler.SchemeName
            });
        builder.Services.AddSecrets(configuration);
        builder.Services.Configure<SecretsOptions>(options => options.EncryptionKey ??= "connections-api-tests-encryption-key");
        builder.Services.AddElsaConnections(configuration);
        builder.Services.Configure<Elsa.Connections.ConnectionsOptions>(options => options.PublicBaseUrl = publicBaseUrl);
        new ConnectionsApiFeature().ConfigureServices(builder.Services);
        configure?.Invoke(builder.Services);

        var app = builder.Build();
        Assert.NotNull(app.Services.GetService<IConnectionManager>());
        app.UseAuthentication();
        app.UseAuthorization();
        new ConnectionsApiFeature().MapEndpoints(app, app.Environment);
        await app.StartAsync();
        return app;
    }

    private sealed class FailingConnectionStore(Func<string, Exception> failure) : IConnectionStore
    {
        public ValueTask<ConnectionDocument?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default) => throw failure(name);

        public ValueTask<bool> IsSecretReferencedAsync(string tenantId, string secretName, string? excludedConnectionName = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<ConnectionDocument>> ListAsync(string tenantId, ConnectionQuery? query = null, CancellationToken cancellationToken = default) => throw failure("list");

        public ValueTask<bool> TryAddAsync(ConnectionDocument document, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask SaveAsync(ConnectionDocument document, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> TryDeleteAsync(string tenantId, string name, ConnectionRevision expected, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class HeaderAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Identity", out var identity) || string.IsNullOrWhiteSpace(identity))
                return Task.FromResult(AuthenticateResult.NoResult());

            var permissions = Request.Headers.TryGetValue("X-Test-Permissions", out var requested) && !string.IsNullOrWhiteSpace(requested)
                ? requested.ToString().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                : [PermissionKey.Wildcard];
            var tenantId = Request.Headers.TryGetValue("X-Test-Tenant", out var tenant) && !string.IsNullOrWhiteSpace(tenant)
                ? tenant.ToString()
                : "tenant-a";
            var principal = Principal(permissions, tenantId);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

        protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
    }
}
