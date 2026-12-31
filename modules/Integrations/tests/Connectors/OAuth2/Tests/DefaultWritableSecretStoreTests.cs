using Elsa.Connections.Core;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;
using Elsa.Secrets;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Integrations.Connectors.OAuth2.Tests;

public sealed class DefaultWritableSecretStoreTests
{
    [Fact]
    public async Task Grant_is_created_in_encrypted_when_the_store_name_is_unset()
    {
        var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(OAuth2TestSupport.ClientCredentialsScheme(preview));

        await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);

        var grant = await harness.Secrets.FindAsync(
            OAuth2TestSupport.TenantId,
            OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName));
        Assert.Equal(SecretStoreNames.Encrypted, grant!.StoreName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Authorization_code_uses_the_configured_store_for_owned_fields_verifiers_and_grants(bool includeEncryptedStore)
    {
        var store = new RecordingSecretStore();
        var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(
            OAuth2TestSupport.AuthorizationCodeScheme(preview),
            timeProvider: new ManualTimeProvider(DateTimeOffset.UnixEpoch),
            configureServices: services => ConfigureStore(services, store, includeEncryptedStore),
            inlineClientSecret: true);

        Assert.Equal(includeEncryptedStore, harness.Services.GetServices<ISecretStore>().Any(item => item is EncryptedSecretStore));

        var ownedName = $"connection:{OAuth2TestSupport.ConnectionName}:{OAuth2SecretFields.ClientSecret.ToLowerInvariant()}";
        var owned = await harness.Secrets.FindAsync(OAuth2TestSupport.TenantId, ownedName);
        Assert.Equal(RecordingSecretStore.StoreName, owned!.StoreName);
        Assert.Equal($"{OAuth2TestSupport.ConnectionName} {OAuth2SecretFields.ClientSecret}", owned.DisplayName);
        Assert.Equal(["owned-by-connection", OAuth2TestSupport.ConnectionName], owned.Tags);
        Assert.Contains(ownedName, store.Written);

        var tokens = harness.Services.GetRequiredService<OAuth2TokenService>();
        var resolver = harness.Services.GetRequiredService<IConnectionResolver>();
        await using var connection = await resolver.ResolveAsync(new ConnectionResolveRequest
        {
            TenantId = OAuth2TestSupport.TenantId,
            Name = OAuth2TestSupport.ConnectionName,
            RequiredType = ConnectionTypeNames.Http,
            Owner = ConnectionOwners.Tenant,
            AllowNeedsAuthorization = true
        });

        var started = await tokens.BeginAuthorizationCodeAsync(connection);
        var pkce = store.Written.Single(name => name.Contains(":oauth2-pkce:", StringComparison.Ordinal));
        var verifier = await harness.Secrets.FindAsync(OAuth2TestSupport.TenantId, pkce);
        Assert.Equal(RecordingSecretStore.StoreName, verifier!.StoreName);
        Assert.Equal(pkce, verifier.DisplayName);
        Assert.Empty(verifier.Tags);
        Assert.Equal(connection.IncarnationId, verifier.OwnerId);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddMinutes(10), verifier.ExpiresAt);
        Assert.True(OAuth2TokenService.TryParseState(started.State, out _, out _, out var nonce));
        Assert.Equal(OAuth2SecretKeys.Pkce(connection.Name, nonce), verifier.Name);

        var code = harness.Server.ApproveAuthorization(new Uri(started.AuthorizationUrl));
        await tokens.CompleteAuthorizationCodeAsync(connection, code, started.State);

        var grantName = OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName);
        var grant = await harness.Secrets.FindAsync(OAuth2TestSupport.TenantId, grantName);
        Assert.Equal(RecordingSecretStore.StoreName, grant!.StoreName);
        Assert.Equal(grantName, grant.DisplayName);
        Assert.Empty(grant.Tags);
        Assert.Contains(grantName, store.Written);
    }

    [Fact]
    public async Task OAuth2_writes_grants_when_the_configured_store_is_present_and_encrypted_is_not()
    {
        var store = new RecordingSecretStore();
        var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(
            OAuth2TestSupport.ClientCredentialsScheme(preview),
            configureServices: services => ConfigureStore(services, store, includeEncryptedStore: false),
            inlineClientSecret: true);

        await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);

        var grantName = OAuth2SecretKeys.Grant(OAuth2TestSupport.ConnectionName);
        var grant = await harness.Secrets.FindAsync(OAuth2TestSupport.TenantId, grantName);
        Assert.Equal(RecordingSecretStore.StoreName, grant!.StoreName);
        Assert.Contains(grantName, store.Written);
        Assert.DoesNotContain(harness.Services.GetServices<ISecretStore>(), item => item is EncryptedSecretStore);
    }

    [Fact]
    public async Task A_store_outage_does_not_invalidate_the_grant()
    {
        var store = new RecordingSecretStore();
        using var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(
            OAuth2TestSupport.AuthorizationCodeScheme(preview),
            configureServices: services => ConfigureStore(services, store, includeEncryptedStore: true));
        await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);

        store.Unavailable = true;
        var failure = await Assert.ThrowsAsync<SecretResolutionException>(
            () => OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint));
        Assert.Equal(SecretResolutionFailureCode.StoreUnavailable, failure.FailureCode);

        store.Unavailable = false;
        using var response = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal(1, harness.Server.TokenRequestCount);
    }

    private static void ConfigureStore(IServiceCollection services, RecordingSecretStore store, bool includeEncryptedStore)
    {
        services.Configure<SecretsOptions>(options => options.DefaultWritableStoreName = RecordingSecretStore.StoreName);
        if (!includeEncryptedStore)
        {
            foreach (var descriptor in services.Where(registration => registration.ImplementationType == typeof(EncryptedSecretStore)).ToArray())
                services.Remove(descriptor);
        }
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretStore>(store));
    }

    private sealed class RecordingSecretStore : SecretStoreBase
    {
        public const string StoreName = "custom-writable";
        public bool Unavailable { get; set; }
        public List<string> Written { get; } = [];

        protected override string TestFailureCode => "unavailable";
        protected override string TestFailureMessage => "Custom store has no value.";

        public override bool IsRecordBacked => true;

        public override SecretStoreDescriptor Descriptor { get; } = new(
            StoreName,
            "Custom writable",
            "Test store",
            SecretStoreCapabilities.Read | SecretStoreCapabilities.Write | SecretStoreCapabilities.Delete | SecretStoreCapabilities.Test | SecretStoreCapabilities.Versioned,
            false);

        public override ValueTask<SecretPayload> WriteAsync(SecretWriteContext context, CancellationToken cancellationToken = default)
        {
            Written.Add(context.Secret.Name);
            return new(new SecretPayload
            {
                Value = context.Payload.Value,
                Metadata = new Dictionary<string, string>(context.Payload.Metadata, StringComparer.OrdinalIgnoreCase)
            });
        }

        public override ValueTask<SecretPayload?> ReadAsync(SecretReadContext context, CancellationToken cancellationToken = default) =>
            Unavailable ? throw new TimeoutException() : new(context.Version.Payload);
    }
}
