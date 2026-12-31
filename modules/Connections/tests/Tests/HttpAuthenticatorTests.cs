using System.Text;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Http;
using Xunit;

namespace Elsa.Connections.Tests;

public sealed class HttpAuthenticatorTests
{
    [Fact]
    public async Task Bearer_PrefixesScheme_AndRefusesDisallowedHost()
    {
        var token = NewCredential("tok");
        var authenticator = new BearerHttpRequestAuthenticator();
        var allowed = new FakeResolvedConnection(
            HttpAuthSchemes.Bearer,
            AllowedHostsPolicy.Fixed("api.example"),
            ("token", token));

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example/v1");
        await authenticator.ApplyAsync(request, allowed);
        Assert.Equal($"Bearer {token}", request.Headers.GetValues("Authorization").Single());

        using var refused = new HttpRequestMessage(HttpMethod.Get, "https://evil.example/v1");
        var ex = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => authenticator.ApplyAsync(refused, allowed).AsTask());
        Assert.Equal(ConnectionFaultCodes.HostNotAllowed, ex.Code);
        Assert.False(ex.IsRetryable);
    }

    [Fact]
    public async Task Basic_SetsAuthorizationHeader()
    {
        var username = NewCredential("u");
        var password = NewCredential("p");
        var authenticator = new BasicHttpRequestAuthenticator();
        var connection = new FakeResolvedConnection(
            HttpAuthSchemes.Basic,
            AllowedHostsPolicy.Any,
            ("password", password),
            settings: new Dictionary<string, string> { [HttpConnectionSettingKeys.Username] = username });

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/");
        await authenticator.ApplyAsync(request, connection);
        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
        Assert.Equal(expected, request.Headers.GetValues("Authorization").Single());
    }

    [Fact]
    public async Task Apply_RequiresHttpsUnlessAllowInsecureHttpIsSet()
    {
        var token = NewCredential("tok");
        var authenticator = new BearerHttpRequestAuthenticator();
        var connection = new FakeResolvedConnection(
            HttpAuthSchemes.Bearer,
            AllowedHostsPolicy.Any,
            ("token", token));

        using var insecure = new HttpRequestMessage(HttpMethod.Get, "http://api.example/v1");
        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => authenticator.ApplyAsync(insecure, connection).AsTask());
        Assert.Equal(ConnectionFaultCodes.InsecureHttp, refused.Code);

        var optedIn = new FakeResolvedConnection(
            HttpAuthSchemes.Bearer,
            AllowedHostsPolicy.Any,
            ("token", token),
            settings: new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowInsecureHttp] = "true" });
        using var allowed = new HttpRequestMessage(HttpMethod.Get, "http://api.example/v1");
        await authenticator.ApplyAsync(allowed, optedIn);
        Assert.Equal($"Bearer {token}", allowed.Headers.GetValues("Authorization").Single());
    }

    [Fact]
    public async Task ApiKey_HeaderPlacement_RefusesDisallowedHost()
    {
        var apiKey = NewCredential("key");
        var authenticator = new ApiKeyHttpRequestAuthenticator();
        var allowed = new FakeResolvedConnection(
            HttpAuthSchemes.ApiKey,
            AllowedHostsPolicy.Fixed("api.example"),
            ("apiKey", apiKey),
            settings: new Dictionary<string, string>
            {
                [HttpConnectionSettingKeys.ApiKeyPlacement] = ApiKeyPlacements.Header,
                [HttpConnectionSettingKeys.ApiKeyHeaderName] = "X-Api-Key"
            });

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example/v1");
        await authenticator.ApplyAsync(request, allowed);
        Assert.Equal(apiKey, request.Headers.GetValues("X-Api-Key").Single());

        using var refused = new HttpRequestMessage(HttpMethod.Get, "https://evil.example/v1");
        var ex = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => authenticator.ApplyAsync(refused, allowed).AsTask());
        Assert.Equal(ConnectionFaultCodes.HostNotAllowed, ex.Code);
        Assert.False(refused.Headers.Contains("X-Api-Key"));
    }

    [Fact]
    public async Task ApiKey_QueryPlacement_PutsKeyOnUri()
    {
        var apiKey = NewCredential("key");
        var authenticator = new ApiKeyHttpRequestAuthenticator();
        var connection = new FakeResolvedConnection(
            HttpAuthSchemes.ApiKey,
            AllowedHostsPolicy.Any,
            ("apiKey", apiKey),
            settings: new Dictionary<string, string>
            {
                [HttpConnectionSettingKeys.ApiKeyPlacement] = ApiKeyPlacements.Query,
                [HttpConnectionSettingKeys.ApiKeyQueryName] = "api_key"
            });

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/resource");
        await authenticator.ApplyAsync(request, connection);
        Assert.Contains($"api_key={apiKey}", request.RequestUri!.Query, StringComparison.Ordinal);
        Assert.False(request.Headers.Contains("Authorization"));

        var hostBound = new FakeResolvedConnection(
            HttpAuthSchemes.ApiKey,
            AllowedHostsPolicy.Fixed("example.test"),
            ("apiKey", apiKey),
            settings: new Dictionary<string, string>
            {
                [HttpConnectionSettingKeys.ApiKeyPlacement] = ApiKeyPlacements.Query,
                [HttpConnectionSettingKeys.ApiKeyQueryName] = "api_key"
            });
        using var refused = new HttpRequestMessage(HttpMethod.Get, "https://evil.example/resource");
        var ex = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => authenticator.ApplyAsync(refused, hostBound).AsTask());
        Assert.Equal(ConnectionFaultCodes.HostNotAllowed, ex.Code);
        Assert.DoesNotContain("api_key=", refused.RequestUri!.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Bearer_RefusesCredentialWithLineBreak()
    {
        var token = $"{NewCredential("tok")}\r\nX-Injected: 1";
        var authenticator = new BearerHttpRequestAuthenticator();
        var connection = new FakeResolvedConnection(
            HttpAuthSchemes.Bearer,
            AllowedHostsPolicy.Any,
            ("token", token));

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/");
        await Assert.ThrowsAsync<InvalidOperationException>(() => authenticator.ApplyAsync(request, connection).AsTask());
        Assert.False(request.Headers.Contains("Authorization"));
    }

    private static string NewCredential(string prefix) => $"{prefix}{Guid.NewGuid():N}";

    private sealed class FakeResolvedConnection : IResolvedConnection
    {
        private readonly Dictionary<string, string> _secrets;

        public FakeResolvedConnection(
            string scheme,
            AllowedHostsPolicy hosts,
            (string Field, string Value) secret,
            IDictionary<string, string>? settings = null)
        {
            AuthScheme = scheme;
            Hosts = hosts;
            Settings = new Dictionary<string, string>(settings ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
            _secrets = new Dictionary<string, string>(StringComparer.Ordinal) { [secret.Field] = secret.Value };
        }

        public string TenantId => "tenant";
        public string Name => "acme";
        public string TypeName => ConnectionTypeNames.Http;
        public string AuthScheme { get; }
        public string Owner => ConnectionOwners.Tenant;
        public string Status => ConnectionStatuses.Ready;
        public IReadOnlyDictionary<string, string> Settings { get; }
        public AllowedHostsPolicy Hosts { get; }
        public CredentialBinding DescribeCredential(string fieldName) => throw new NotSupportedException();

        public ValueTask<SensitiveValue> GetSensitiveAsync(string fieldName, CancellationToken cancellationToken = default) =>
            new(new SensitiveValue(_secrets[fieldName]));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
