using System.Net;
using System.Text.Json;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.NamedCredentials;
using Elsa.Connections.Core.Persistence;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Integrations.Connectors.OAuth2.Tests;

public sealed class TokenRefreshAndStoreTests
{
    [Fact]
    public async Task Refresh_on_401_uses_compare_and_swap()
    {
        var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(
            OAuth2TestSupport.AuthorizationCodeScheme(preview),
            configureServer: mock => mock.UnauthorizedOnce = true);

        await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);
        var before = (await harness.Secrets.FindAsync(OAuth2TestSupport.TenantId, OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName)))?.CurrentVersion ?? 0;

        using var refused = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        using var response = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint, refreshCredentials: true);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = (await harness.Secrets.FindAsync(OAuth2TestSupport.TenantId, OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName)))?.CurrentVersion ?? 0;
        Assert.True(after > before, "A 401 refresh must write a new grant version.");
    }

    [Fact]
    public async Task Refresh_on_expiry_writes_a_new_grant_version()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(
            OAuth2TestSupport.ClientCredentialsScheme(preview),
            configureServer: mock => mock.AccessTokenLifetimeSeconds = 90,
            timeProvider: clock);

        var first = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var before = (await harness.Secrets.FindAsync(OAuth2TestSupport.TenantId, OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName)))?.CurrentVersion ?? 0;

        clock.Advance(TimeSpan.FromMinutes(2));
        var second = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var after = (await harness.Secrets.FindAsync(OAuth2TestSupport.TenantId, OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName)))?.CurrentVersion ?? 0;
        Assert.True(after > before);
    }

    [Fact]
    public async Task Refresh_that_omits_refresh_token_still_refreshes_after_a_later_expiry()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(
            OAuth2TestSupport.AuthorizationCodeScheme(preview),
            configureServer: mock => mock.AccessTokenLifetimeSeconds = 90,
            timeProvider: clock);

        await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);
        var first = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        harness.Server.OmitRefreshTokenOnRefresh = true;
        clock.Advance(TimeSpan.FromMinutes(2));
        var afterOmittedRefresh = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, afterOmittedRefresh.StatusCode);

        var grant = await harness.SecretValues.ResolveAsync(
            OAuth2TestSupport.TenantId,
            new SecretReference(OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName)));
        Assert.Contains("refresh_token", grant.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("\"refresh_token\":null", grant.Value, StringComparison.Ordinal);

        clock.Advance(TimeSpan.FromMinutes(2));
        var afterLaterExpiry = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, afterLaterExpiry.StatusCode);
    }

    [Fact]
    public async Task Refresh_accepts_expires_in_as_a_numeric_string()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(
            OAuth2TestSupport.ClientCredentialsScheme(preview),
            configureServer: mock =>
            {
                mock.AccessTokenLifetimeSeconds = 90;
                mock.ExpiresInAsString = true;
            },
            timeProvider: clock);

        var first = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var before = (await harness.Secrets.FindAsync(OAuth2TestSupport.TenantId, OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName)))?.CurrentVersion ?? 0;

        clock.Advance(TimeSpan.FromMinutes(2));
        var second = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var after = (await harness.Secrets.FindAsync(OAuth2TestSupport.TenantId, OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName)))?.CurrentVersion ?? 0;
        Assert.True(after > before);
    }

    [Fact]
    public async Task Refresh_with_no_expires_in_does_not_refresh_again()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(
            OAuth2TestSupport.ClientCredentialsScheme(preview),
            configureServer: mock => mock.AccessTokenLifetimeSeconds = 90,
            timeProvider: clock);

        var first = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        harness.Server.OmitExpiresIn = true;
        clock.Advance(TimeSpan.FromMinutes(2));
        var refreshed = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);

        var grant = await harness.SecretValues.ResolveAsync(
            OAuth2TestSupport.TenantId,
            new SecretReference(OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName)));
        Assert.NotNull(grant.Value);
        using var data = JsonDocument.Parse(grant.Value);
        Assert.Equal("Bearer", data.RootElement.GetProperty("token_type").GetString());
        Assert.Equal("read", data.RootElement.GetProperty("scope").GetString());
        Assert.Equal(JsonValueKind.Null, data.RootElement.GetProperty("expires_at").ValueKind);

        var tokenCalls = harness.Server.TokenRequestCount;
        var again = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(tokenCalls, harness.Server.TokenRequestCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_late_provider_response_uses_the_grant_another_worker_saved_first(bool refresh)
    {
        using var preview = new MockOAuthServer();
        var scheme = refresh ? OAuth2TestSupport.AuthorizationCodeScheme(preview) : OAuth2TestSupport.ClientCredentialsScheme(preview);
        await using var harness = await OAuth2TestSupport.StartAsync(scheme);
        if (refresh)
        {
            // Both refreshes can succeed at this provider. The losing write must still discard its reply.
            harness.Server.OmitRefreshTokenOnRefresh = true;
            await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);
        }

        var tokens = harness.Services.GetRequiredService<OAuth2TokenService>();
        await using var original = await OAuth2TestSupport.ResolveAsync(harness);
        OAuth2Grant? winner = null;
        harness.Server.BeforeNextTokenReply = async () =>
        {
            await using var scope = harness.Services.CreateAsyncScope();
            var competing = scope.ServiceProvider.GetRequiredService<OAuth2TokenService>();
            await using var other = await OAuth2TestSupport.ResolveAsync(harness);
            winner = await competing.GetValidGrantAsync(other, forceRefresh: refresh);
        };

        var late = await tokens.GetValidGrantAsync(original, forceRefresh: refresh);
        Assert.NotNull(winner);
        Assert.Equal(winner, late);
        Assert.Equal(refresh ? 3 : 2, harness.Server.TokenRequestCount);
        await using var current = await OAuth2TestSupport.ResolveAsync(harness);
        Assert.Equal(winner, await tokens.GetValidGrantAsync(current));
        Assert.Equal(refresh ? 2 : 1, winner.Version);
        Assert.Equal(refresh ? 3 : 2, harness.Server.TokenRequestCount);
    }

    [Fact]
    public async Task A_revocation_during_the_provider_call_prevents_saving_the_reply()
    {
        using var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(OAuth2TestSupport.ClientCredentialsScheme(preview));
        var tokens = harness.Services.GetRequiredService<OAuth2TokenService>();
        await using var current = await OAuth2TestSupport.ResolveAsync(harness);
        var connectionStore = harness.Services.GetRequiredService<IConnectionStore>();
        harness.Server.BeforeNextTokenReply = async () =>
        {
            var document = await connectionStore.FindAsync(current.TenantId, current.Name);
            Assert.NotNull(document);
            document.State.Status = ConnectionStatuses.Revoked;
            await connectionStore.SaveAsync(document);
        };

        await Assert.ThrowsAsync<ConnectionConflictException>(() => tokens.GetValidGrantAsync(current).AsTask());
        Assert.Equal(1, harness.Server.TokenRequestCount);
        Assert.Null(await harness.Secrets.FindAsync(current.TenantId, OAuth2SecretKeys.Grant(current.Name)));
        Assert.Equal(ConnectionStatuses.Revoked, (await connectionStore.FindAsync(current.TenantId, current.Name))!.State.Status);
    }

    [Fact]
    public async Task Only_one_of_32_writers_can_replace_the_same_grant_version()
    {
        using var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(OAuth2TestSupport.ClientCredentialsScheme(preview));
        using var first = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await using var connection = await OAuth2TestSupport.ResolveAsync(harness);
        var credentials = harness.Services.GetRequiredService<OAuth2Credentials>();
        var attempts = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => credentials.OpenGrantAsync(connection, default)));
        Assert.All(attempts, attempt => Assert.Equal(1, attempt.Version));

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = attempts.Select(WriteAsync).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(writes);
        var winner = Assert.Single(results.OfType<string>());
        Assert.Equal(31, results.Count(value => value is null));
        var stored = await credentials.OpenGrantAsync(connection, default);
        Assert.Equal(2, stored.Version);
        Assert.Equal(winner, stored.Value);

        async Task<string?> WriteAsync(SecretExchange attempt, int index)
        {
            await start.Task;
            var payload = JsonSerializer.Serialize(new { access_token = $"candidate-{index}" });
            try
            {
                Assert.Equal(2, await attempt.CompleteAsync(payload));
                return payload;
            }
            catch (SecretVersionConflictException)
            {
                return null;
            }
        }
    }

    [Fact]
    public async Task Deleting_a_grant_before_the_refresh_finishes_does_not_recreate_it()
    {
        using var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(OAuth2TestSupport.AuthorizationCodeScheme(preview));
        await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);
        var name = OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName);
        harness.Server.BeforeNextTokenReply = async () =>
            Assert.True(await harness.Secrets.DeleteAsync(OAuth2TestSupport.TenantId, name));

        await Assert.ThrowsAsync<SecretNotFoundException>(() =>
            OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint, refreshCredentials: true));
        Assert.Null(await harness.Secrets.FindAsync(OAuth2TestSupport.TenantId, name));
    }
}
