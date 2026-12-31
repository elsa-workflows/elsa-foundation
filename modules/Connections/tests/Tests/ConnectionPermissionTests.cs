using System.Security.Claims;
using Elsa.Activities.Http.Connections;
using Elsa.Activities;
using Elsa.Connections.Authorization;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Management.Update;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Types;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Values;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Elsa.Connections.Tests;

public sealed class ConnectionPermissionTests
{
    private const string Tenant = "tenant-a";

    [Fact]
    public void The_catalog_carries_only_the_connection_admin_rights()
    {
        var keys = new ConnectionsPermissionContributor().Contribute().Select(permission => permission.Key);

        Assert.Equal([ConnectionsPermissions.Manage, ConnectionsPermissions.BindSecret, ConnectionsPermissions.Test], keys);
    }

    [Fact]
    public async Task ResolveAndApply_DoNotAskTheCallerForAnyConnectionRight()
    {
        var gate = new RecordingGate();
        await using var provider = CreateProvider(gate, workflows: true);
        await using var scope = provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        var resolver = scope.ServiceProvider.GetRequiredService<IConnectionResolver>();
        var applicator = scope.ServiceProvider.GetRequiredService<IHttpConnectionApplicator>();

        await manager.CreateAsync(Tenant, BearerRequest("published-apply"));
        gate.DenyManage = gate.DenyTest = gate.DenyBindSecret = true;

        await using var resolved = await resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "published-apply" });
        Assert.Equal("published-apply", resolved.Name);

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example/v1");
        await applicator.ApplyAsync(
            request,
            new ConnectionReference("published-apply", "http"));
        Assert.True(request.Headers.Contains("Authorization"));
    }

    [Fact]
    public async Task Apply_RefusesABlankBoundName()
    {
        await using var provider = CreateProvider(new RecordingGate(), workflows: true);
        await using var scope = provider.CreateAsyncScope();
        var applicator = scope.ServiceProvider.GetRequiredService<IHttpConnectionApplicator>();

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example/v1");
        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => applicator.ApplyAsync(
            request,
            new ConnectionReference { Name = "  ", Type = "http" }).AsTask());
        Assert.Equal(ConnectionFaultCodes.Unavailable, refused.Code);
        Assert.False(request.Headers.Contains("Authorization"));
    }

    [Fact]
    public async Task BindingAnExistingSecret_RequiresBindSecretPermission()
    {
        await using var provider = CreateProvider(new RecordingGate { DenyBindSecret = true });
        await using var scope = provider.CreateAsyncScope();
        var secrets = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();

        await secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "existing-token",
            Value = "tok",
            TypeName = SecretTypeNames.Text
        });

        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "bound",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "existing-token" }
            }
        }).AsTask());
        Assert.Equal(ConnectionFaultCodes.Forbidden, refused.Code);
    }

    [Fact]
    public async Task BindingANamedCredential_RequiresBindSecretPermission()
    {
        await using var provider = CreateProvider(new RecordingGate { DenyBindSecret = true });
        await using var scope = provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();

        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "named",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new()
                {
                    SourceKind = ConnectionCredentialSourceKinds.NamedCredential,
                    NamedCredentialName = "payments"
                }
            }
        }).AsTask());
        Assert.Equal(ConnectionFaultCodes.Forbidden, refused.Code);
    }

    [Fact]
    public async Task AnOwnedSecretValue_DoesNotRequireBindSecretPermission()
    {
        var gate = new RecordingGate { DenyBindSecret = true };
        await using var provider = CreateProvider(gate);
        await using var scope = provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();

        var created = await manager.CreateAsync(Tenant, BearerRequest("owned"));
        Assert.Equal("owned", created.Name);
        Assert.Empty(gate.BindCalls);
    }

    [Fact]
    public async Task UpdatingHostsOnABoundExistingSecret_RequiresBindSecretPermission()
    {
        var gate = new RecordingGate();
        await using var provider = CreateProvider(gate);
        await using var scope = provider.CreateAsyncScope();
        var secrets = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        var operations = new ConnectionOperations(scope.ServiceProvider);

        await secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "existing-token",
            Value = "tok",
            TypeName = SecretTypeNames.Text
        });
        await manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "retarget",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "existing-token" }
            }
        });

        gate.DenyBindSecret = true;
        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => operations.UpdateAsync(Tenant, "retarget", new UpdateConnectionRequest
        {
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "other.example" }
        }).AsTask());
        Assert.Equal(ConnectionFaultCodes.Forbidden, refused.Code);
    }

    [Fact]
    public async Task UpdatingHostsOnAnExistingSecretWithOwnedNamePrefix_RequiresBindSecretPermission()
    {
        var gate = new RecordingGate();
        await using var provider = CreateProvider(gate);
        await using var scope = provider.CreateAsyncScope();
        var secrets = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        var operations = new ConnectionOperations(scope.ServiceProvider);
        const string secretName = "connection:prefix-retarget:token";

        await secrets.CreateAsync(Tenant, new CreateSecretRequest { Name = secretName, Value = "tok" });
        await manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "prefix-retarget",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = secretName }
            }
        });

        gate.DenyBindSecret = true;
        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => operations.UpdateAsync(Tenant, "prefix-retarget", new UpdateConnectionRequest
        {
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "other.example" }
        }).AsTask());
        Assert.Equal(ConnectionFaultCodes.Forbidden, refused.Code);
    }

    [Fact]
    public async Task UpdatingOnlyThePortOnABoundConnection_RequiresBindSecretPermission()
    {
        var gate = new RecordingGate();
        await using var provider = CreateProvider(gate);
        await using var scope = provider.CreateAsyncScope();
        var secrets = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        var operations = new ConnectionOperations(scope.ServiceProvider);

        await secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "existing-token",
            Value = "tok",
            TypeName = SecretTypeNames.Text
        });
        await manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "port-retarget",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.BaseUrl] = "https://api.example/v1" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "existing-token" }
            }
        });

        gate.DenyBindSecret = true;
        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => operations.UpdateAsync(Tenant, "port-retarget", new UpdateConnectionRequest
        {
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.BaseUrl] = "https://api.example:8443/v1" }
        }).AsTask());
        Assert.Equal(ConnectionFaultCodes.Forbidden, refused.Code);
    }

    [Theory]
    [InlineData(TokenEndpointScheme.TokenUrl, "http://evil.example/token")]
    [InlineData(TokenEndpointScheme.TokenUrl, "http://login.example:8443/token")]
    [InlineData(HttpConnectionSettingKeys.AllowInsecureHttp, "true")] // The token endpoint already uses plain HTTP, the requests don't.
    public async Task UpdatingWhereTheSchemeSendsABoundSecret_RequiresBindSecretPermission(string setting, string value)
    {
        var gate = new RecordingGate();
        await using var provider = CreateProvider(gate, scheme: new TokenEndpointScheme());
        await using var scope = provider.CreateAsyncScope();
        var secrets = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        var operations = new ConnectionOperations(scope.ServiceProvider);
        var settings = new Dictionary<string, string>
        {
            [HttpConnectionSettingKeys.AllowedHosts] = "api.example",
            [TokenEndpointScheme.TokenUrl] = "http://login.example/token"
        };
        await secrets.CreateAsync(Tenant, new CreateSecretRequest { Name = "client-secret", Value = "made-up", TypeName = SecretTypeNames.Text });
        await scope.ServiceProvider.GetRequiredService<IConnectionManager>().CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "exchange",
            AuthScheme = HttpAuthSchemes.OAuth2,
            Settings = settings,
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput> { ["clientSecret"] = new() { ExistingSecretName = "client-secret" } }
        });
        gate.DenyBindSecret = true;

        settings[TokenEndpointScheme.Scopes] = "https://api.example/.default"; // A scope can look like a URL, but nothing is sent there.
        await operations.UpdateAsync(Tenant, "exchange", new UpdateConnectionRequest { Settings = settings });
        settings[setting] = value;
        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() =>
            operations.UpdateAsync(Tenant, "exchange", new UpdateConnectionRequest { Settings = settings }).AsTask());

        Assert.Equal(ConnectionFaultCodes.Forbidden, refused.Code);
    }

    [Fact]
    public async Task Test_RequiresTestPermission()
    {
        var gate = new RecordingGate { DenyTest = true };
        await using var provider = CreateProvider(gate);
        await using var scope = provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        var operations = new ConnectionOperations(scope.ServiceProvider);

        await manager.CreateAsync(Tenant, BearerRequest("needs-test"));
        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => operations.TestAsync(Tenant, "needs-test").AsTask());
        Assert.Equal(ConnectionFaultCodes.Forbidden, refused.Code);
        Assert.Equal([ConnectionsPermissions.Test], gate.TestCalls);
    }

    [Fact]
    public async Task DeleteAndRevoke_RequireManagePermission()
    {
        var gate = new RecordingGate { DenyManage = true };
        await using var provider = CreateProvider(gate);
        await using var scope = provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        var operations = new ConnectionOperations(scope.ServiceProvider);

        var delete = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => manager.DeleteAsync(Tenant, "any").AsTask());
        var revoke = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => operations.RevokeAsync(Tenant, "any").AsTask());
        Assert.Equal(ConnectionFaultCodes.Forbidden, delete.Code);
        Assert.Equal(ConnectionFaultCodes.Forbidden, revoke.Code);
    }

    [Fact]
    public async Task Create_WithInvalidCredentialSources_IsAnArgumentExceptionEvenWhenManageIsRefused()
    {
        await using var provider = CreateProvider(new RecordingGate { DenyManage = true });
        await using var scope = provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        var request = BearerRequest("invalid-source");
        request.SecretFields = InvalidCredentialSources;

        await Assert.ThrowsAsync<ArgumentException>(() => manager.CreateAsync(Tenant, request).AsTask());
    }

    [Theory]
    [InlineData("credential sources")]
    [InlineData("settings")]
    public async Task Update_WithAnInvalidRequest_IsAnArgumentExceptionEvenWhenManageIsRefused(string invalidPart)
    {
        var gate = new RecordingGate();
        await using var provider = CreateProvider(gate);
        await using var scope = provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        var operations = new ConnectionOperations(scope.ServiceProvider);
        await manager.CreateAsync(Tenant, BearerRequest("update-invalid"));
        gate.DenyManage = true;
        var request = invalidPart == "settings"
            // An http connection needs a base URL or allowed hosts.
            ? new UpdateConnectionRequest { Settings = new Dictionary<string, string>() }
            : new UpdateConnectionRequest { SecretFields = InvalidCredentialSources };

        await Assert.ThrowsAsync<ArgumentException>(() => operations.UpdateAsync(Tenant, "update-invalid", request).AsTask());
    }

    [Fact]
    public async Task HttpContextGate_RefusesWhenThereIsNoPrincipal()
    {
        var authorization = new FakeAuthorization();
        var accessor = new HttpContextAccessor();
        var gate = new HttpContextConnectionPermissionGate(authorization, accessor);

        var bind = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => gate.EnsureBindSecretAsync(Tenant).AsTask());
        var manage = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => gate.EnsureManageAsync(Tenant).AsTask());
        var test = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => gate.EnsureTestAsync(Tenant).AsTask());
        Assert.Equal(ConnectionFaultCodes.Forbidden, bind.Code);
        Assert.Equal(ConnectionFaultCodes.Forbidden, manage.Code);
        Assert.Equal(ConnectionFaultCodes.Forbidden, test.Code);
        Assert.Empty(authorization.Seen);
    }

    [Fact]
    public async Task HttpContextGate_EnforcesEachRightForAnAuthenticatedPrincipal()
    {
        var authorization = new FakeAuthorization { Allowed = { ConnectionsPermissions.Manage } };
        var accessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(IdentityClaimTypes.TenantId, Tenant)],
                    authenticationType: "test"))
            }
        };
        var gate = new HttpContextConnectionPermissionGate(authorization, accessor);

        await gate.EnsureManageAsync(Tenant);

        var refused = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => gate.EnsureBindSecretAsync(Tenant).AsTask());
        Assert.Equal(ConnectionFaultCodes.Forbidden, refused.Code);
        Assert.Equal([ConnectionsPermissions.Manage, ConnectionsPermissions.BindSecret], authorization.Seen);
    }

    private static CreateConnectionRequest BearerRequest(string name) => new()
    {
        Name = name,
        AuthScheme = HttpAuthSchemes.Bearer,
        Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
        SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { Value = "tok" }
        }
    };

    private static Dictionary<string, ConnectionSecretFieldInput> InvalidCredentialSources => new()
    {
        [HttpConnectionSecretFields.Token] = new() { SourceKind = "unknown-source", Value = "tok" }
    };

    private static ServiceProvider CreateProvider(RecordingGate gate, bool workflows = false, IAuthenticationSchemeProvider? scheme = null) =>
        ConnectionsTestComposition.CreateProvider(workflows: workflows, configure: services =>
        {
            services.Replace(ServiceDescriptor.Scoped<IConnectionPermissionGate>(_ => gate));
            if (scheme is not null)
                services.AddSingleton(scheme);
            if (workflows)
            {
                services.Replace(ServiceDescriptor.Scoped<IWorkflowExecutionPartitionAccessor>(_ => new FixedPartition(Tenant)));
                services.Replace(ServiceDescriptor.Scoped<IRuntimeSecretMask, DefaultRuntimeSecretMask>());
            }
        });

    private sealed class TokenEndpointScheme : IAuthenticationSchemeProvider
    {
        public const string TokenUrl = "tokenUrl";
        public const string Scopes = "scopes";

        public AuthSchemeDescriptor Descriptor { get; } = new(
            HttpAuthSchemes.OAuth2,
            "Token endpoint",
            [
                new AuthSchemeField(TokenUrl, "Token URL", Sensitive: false, "text"),
                new AuthSchemeField(Scopes, "Scopes", Sensitive: false, "text"),
                new AuthSchemeField("clientSecret", "Client secret", Sensitive: true, "password")
            ],
            HasInteractiveAuthorization: false,
            HasRefreshableState: false,
            HasRevocation: false,
            RequiresWritableStore: false);

        public CredentialDestinations DestinationsOf(string fieldName, IReadOnlyDictionary<string, string> settings, CredentialDestinations requests) =>
            new(AllowedHostsPolicy.Fixed(new Uri(settings[TokenUrl]).Host), AllowInsecureHttp: true, [new Uri(settings[TokenUrl])]);
    }

    private sealed class RecordingGate : IConnectionPermissionGate
    {
        public bool DenyBindSecret { get; set; }
        public bool DenyManage { get; set; }
        public bool DenyTest { get; set; }
        public List<string> BindCalls { get; } = [];
        public List<string> TestCalls { get; } = [];

        public ValueTask EnsureManageAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            if (DenyManage)
            {
                throw new ConnectionUnavailableException(
                    "connection",
                    ConnectionFaultCodes.Forbidden,
                    $"Permission '{ConnectionsPermissions.Manage}' is required.");
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask EnsureTestAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            TestCalls.Add(ConnectionsPermissions.Test);
            if (DenyTest)
            {
                throw new ConnectionUnavailableException(
                    "connection",
                    ConnectionFaultCodes.Forbidden,
                    $"Permission '{ConnectionsPermissions.Test}' is required.");
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask EnsureBindSecretAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            BindCalls.Add(tenantId);
            if (DenyBindSecret)
            {
                throw new ConnectionUnavailableException(
                    "connection",
                    ConnectionFaultCodes.Forbidden,
                    $"Permission '{ConnectionsPermissions.BindSecret}' is required.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeAuthorization : IPermissionAuthorizationService
    {
        public HashSet<string> Allowed { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Seen { get; } = [];

        public ValueTask<PermissionEvaluationResult> AuthorizeAsync(
            PermissionEvaluationContext context,
            CancellationToken cancellationToken = default)
        {
            Seen.Add(context.Permission);
            return new(Allowed.Contains(context.Permission)
                ? PermissionEvaluationResult.Success
                : PermissionEvaluationResult.Denied());
        }
    }

    private sealed class FixedPartition(string value) : IWorkflowExecutionPartitionAccessor
    {
        public WorkflowExecutionPartition Current { get; } = new(value);
    }
}
