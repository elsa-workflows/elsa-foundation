using System.Net;
using System.Text.Json.Nodes;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Integrations.Connectors.OAuth2.Tests;

public sealed class ConcurrentGrantRefreshTests
{
    [Fact]
    public async Task A_refused_competing_refresh_does_not_lose_the_rotated_grant()
    {
        await using var harness = await StartInteractiveAsync();
        await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);
        harness.Server.BeforeNextTokenReply = async () =>
        {
            // The provider already consumed the first refresh token, but the reply is still in flight.
            await using var scope = harness.Services.CreateAsyncScope();
            await Assert.ThrowsAsync<ConnectionUnavailableException>(() =>
                OAuth2TestSupport.SendAsync(scope.ServiceProvider, harness.Server.ResourceEndpoint, refreshCredentials: true));
        };

        using var response = await RefreshAsync(harness);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await CurrentDocumentAsync(harness);
        Assert.Equal(ConnectionStatuses.Ready, document.State.Status);
        Assert.Equal(2, document.State.GrantSecretVersion);
        using var next = await RefreshAsync(harness);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal(3, (await CurrentDocumentAsync(harness)).State.GrantSecretVersion);
    }

    [Fact]
    public async Task Editing_the_display_name_during_refresh_preserves_the_edit_and_the_rotated_token()
    {
        await using var harness = await StartInteractiveAsync();
        await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);
        harness.Server.BeforeNextTokenReply = () => RenameAsync(harness);

        using var response = await RefreshAsync(harness);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await CurrentDocumentAsync(harness);
        Assert.Equal("New label", saved.Definition.DisplayName);
        Assert.Equal(2, saved.State.GrantSecretVersion);
        using var next = await RefreshAsync(harness);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    [Fact]
    public async Task A_connection_resolved_before_another_worker_acquired_a_grant_reuses_that_grant()
    {
        using var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(OAuth2TestSupport.ClientCredentialsScheme(preview));
        await using var earlier = await OAuth2TestSupport.ResolveAsync(harness);
        using var first = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var tokens = harness.Services.GetRequiredService<OAuth2TokenService>();
        var grant = await tokens.GetValidGrantAsync(earlier);

        Assert.Equal(1, grant.Version);
        Assert.Equal(1, harness.Server.TokenRequestCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task A_late_refusal_checks_the_saved_grant_even_before_the_winner_updates_the_connection(HttpStatusCode status)
    {
        await using var harness = await StartInteractiveAsync();
        await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);
        await using var connection = await OAuth2TestSupport.ResolveAsync(harness);
        var credentials = harness.Services.GetRequiredService<OAuth2Credentials>();
        var tokens = harness.Services.GetRequiredService<OAuth2TokenService>();
        harness.Server.TokenErrorStatus = status;
        harness.Server.TokenErrorBody = new { error = "invalid_grant" };
        harness.Server.BeforeNextTokenReply = async () =>
        {
            var pending = await credentials.OpenGrantAsync(connection, default);
            var winner = JsonNode.Parse(pending.Value!)!;
            winner["access_token"] = "winner";
            Assert.Equal(2, await pending.CompleteAsync(winner.ToJsonString()));
        };

        var grant = await tokens.GetValidGrantAsync(connection, forceRefresh: true);

        Assert.Equal("winner", grant.AccessToken);
        Assert.Equal(2, grant.Version);
        Assert.Equal(ConnectionStatuses.Ready, (await CurrentDocumentAsync(harness)).State.Status);
        Assert.Equal(2, harness.Server.TokenRequestCount);
    }

    [Fact]
    public async Task A_status_conflict_retries_only_the_connection_save()
    {
        await using var harness = await StartInteractiveAsync();
        await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);
        await using var connection = await OAuth2TestSupport.ResolveAsync(harness);
        var connectionStore = new ConcurrentEdit(harness.Services.GetRequiredService<IConnectionStore>());
        var tokens = ActivatorUtilities.CreateInstance<OAuth2TokenService>(harness.Services, connectionStore);

        var grant = await tokens.GetValidGrantAsync(connection, forceRefresh: true);

        Assert.Equal(2, grant.Version);
        Assert.Equal(2, connectionStore.SaveAttempts);
        Assert.Equal(2, harness.Server.TokenRequestCount);
        var saved = await CurrentDocumentAsync(harness);
        Assert.Equal("Edited before save", saved.Definition.DisplayName);
        Assert.Equal(2, saved.State.GrantSecretVersion);
        Assert.Equal(ConnectionStatuses.Ready, saved.State.Status);
    }

    [Fact]
    public async Task Changing_the_client_during_refresh_prevents_saving_the_reply()
    {
        await using var harness = await StartInteractiveAsync();
        await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);
        harness.Server.BeforeNextTokenReply = async () =>
        {
            var document = await CurrentDocumentAsync(harness);
            document.Definition.Settings[OAuth2SettingKeys.ClientId] = "another-client";
            await harness.Services.GetRequiredService<IConnectionStore>().SaveAsync(document);
        };

        await Assert.ThrowsAsync<ConnectionConflictException>(() => RefreshAsync(harness));

        var stored = await harness.Secrets.FindAsync(OAuth2TestSupport.TenantId, OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName));
        Assert.Equal(1, stored!.CurrentVersion);
        Assert.Equal(2, harness.Server.TokenRequestCount);
    }

    [Fact]
    public async Task A_browser_return_still_requires_the_revision_that_started_sign_in()
    {
        await using var harness = await StartInteractiveAsync();
        var tokens = harness.Services.GetRequiredService<OAuth2TokenService>();
        await using var connection = await OAuth2TestSupport.ResolveAsync(harness, allowNeedsAuthorization: true);
        var started = await tokens.BeginAuthorizationCodeAsync(connection);
        var code = harness.Server.ApproveAuthorization(new Uri(started.AuthorizationUrl));
        harness.Server.BeforeNextTokenReply = () => RenameAsync(harness);

        await Assert.ThrowsAsync<ConnectionConflictException>(() =>
            tokens.CompleteAuthorizationCodeAsync(connection, code, started.State).AsTask());

        Assert.Null(await harness.Secrets.FindAsync(connection.TenantId, OAuth2SecretKeys.Grant(connection.Name)));
        Assert.Equal(ConnectionStatuses.NeedsAuthorization, (await CurrentDocumentAsync(harness)).State.Status);
    }

    [Fact]
    public async Task Persistent_status_conflicts_stop_without_repeating_the_provider_request()
    {
        await using var harness = await StartInteractiveAsync();
        await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);
        await using var connection = await OAuth2TestSupport.ResolveAsync(harness);
        var connectionStore = new ConcurrentEdit(harness.Services.GetRequiredService<IConnectionStore>(), conflicts: 10);
        var tokens = ActivatorUtilities.CreateInstance<OAuth2TokenService>(harness.Services, connectionStore);

        await Assert.ThrowsAsync<ConnectionConflictException>(() => tokens.GetValidGrantAsync(connection, forceRefresh: true).AsTask());

        Assert.InRange(connectionStore.SaveAttempts, 2, 10);
        Assert.Equal(2, harness.Server.TokenRequestCount);
        using var next = await RefreshAsync(harness);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    private static Task<OAuth2Harness> StartInteractiveAsync()
    {
        using var preview = new MockOAuthServer();
        return OAuth2TestSupport.StartAsync(OAuth2TestSupport.AuthorizationCodeScheme(preview));
    }

    private static async Task RenameAsync(OAuth2Harness harness)
    {
        var document = await CurrentDocumentAsync(harness);
        document.Definition.DisplayName = "New label";
        await harness.Services.GetRequiredService<IConnectionStore>().SaveAsync(document);
    }

    private static Task<HttpResponseMessage> RefreshAsync(OAuth2Harness harness) =>
        OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint, refreshCredentials: true);

    private static async Task<ConnectionDocument> CurrentDocumentAsync(OAuth2Harness harness)
    {
        var connectionStore = harness.Services.GetRequiredService<IConnectionStore>();
        var document = await connectionStore.FindAsync(OAuth2TestSupport.TenantId, OAuth2TestSupport.ConnectionName);
        Assert.NotNull(document);
        return document;
    }

    private sealed class ConcurrentEdit(IConnectionStore inner, int conflicts = 1) : IConnectionStore
    {
        public int SaveAttempts { get; private set; }

        public ValueTask<ConnectionDocument?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default) =>
            inner.FindAsync(tenantId, name, cancellationToken);

        public async ValueTask SaveAsync(ConnectionDocument document, CancellationToken cancellationToken = default)
        {
            if (++SaveAttempts <= conflicts)
            {
                var other = await inner.FindAsync(document.Definition.TenantId, document.Definition.Name, cancellationToken);
                Assert.NotNull(other);
                other.Definition.DisplayName = "Edited before save";
                await inner.SaveAsync(other, cancellationToken);
            }

            await inner.SaveAsync(document, cancellationToken);
        }

        public ValueTask<bool> TryAddAsync(ConnectionDocument document, CancellationToken cancellationToken = default) =>
            inner.TryAddAsync(document, cancellationToken);

        public ValueTask<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken = default) =>
            inner.DeleteAsync(tenantId, name, cancellationToken);

        public ValueTask<bool> DeleteAsync(string tenantId, string name, int expectedVersion, CancellationToken cancellationToken = default) =>
            inner.DeleteAsync(tenantId, name, expectedVersion, cancellationToken);

        public ValueTask<IReadOnlyList<ConnectionDocument>> ListAsync(string tenantId, ConnectionQuery? query = null, CancellationToken cancellationToken = default) =>
            inner.ListAsync(tenantId, query, cancellationToken);

        public ValueTask<bool> IsSecretReferencedAsync(string tenantId, string secretName, string? excludedConnectionName = null, CancellationToken cancellationToken = default) =>
            inner.IsSecretReferencedAsync(tenantId, secretName, excludedConnectionName, cancellationToken);
    }
}
