using Elsa.Connections.Core;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Management.Update;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Primitives.Persistence;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Connections.Tests;

public sealed class ConnectionManagerAndResolverTests : IAsyncDisposable
{
    private const string Tenant = "tenant-a";

    // Shared arrange for the tests that script secret-store faults and race the connection save.
    private readonly FakeTimeProvider _clock = new();
    private readonly SaveInterceptor _interceptor = new();
    private readonly ScriptedSecretOperations _secretHooks = new();
    private readonly RecordingLogger _logger = new();
    private readonly ServiceProvider _provider;
    private readonly AsyncServiceScope _scope;
    private readonly IConnectionManager _manager;
    private readonly ConnectionOperations _operations;
    private readonly ISecretAdministration _secrets;
    private readonly IConnectionResolver _resolver;

    public ConnectionManagerAndResolverTests()
    {
        _provider = CreateInstrumentedProvider();
        _scope = _provider.CreateAsyncScope();
        _manager = _scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        _operations = new(_scope.ServiceProvider);
        _secrets = _scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        Assert.Null(_scope.ServiceProvider.GetService<ISecretOperations>());
        _resolver = _scope.ServiceProvider.GetRequiredService<IConnectionResolver>();
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _provider.DisposeAsync();
    }

    [Fact]
    public async Task Resolved_revision_matches_its_snapshot_while_later_resolution_observes_a_save()
    {
        await CreateConnectionAsync("versioned");
        var connectionStore = _scope.ServiceProvider.GetRequiredService<IConnectionStore>();
        var before = (await connectionStore.FindAsync(Tenant, "versioned"))!.State.Version;
        await using var original = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "versioned" });
        Assert.True(before > 0);
        Assert.Equal(before, original.Version);
        Assert.False(string.IsNullOrWhiteSpace(original.IncarnationId));

        await _operations.UpdateAsync(Tenant, "versioned", new UpdateConnectionRequest { DisplayName = "Updated" });
        var after = (await connectionStore.FindAsync(Tenant, "versioned"))!.State.Version;
        await using var current = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "versioned" });
        Assert.True(after > before);
        Assert.Equal(after, current.Version);
        Assert.Equal(before, original.Version);
        Assert.Equal(original.IncarnationId, current.IncarnationId);
    }

    [Fact]
    public async Task Delete_and_recreate_of_the_same_name_has_a_distinct_creation_identity_even_when_versions_repeat()
    {
        await CreateConnectionAsync("recreated");
        await using var original = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "recreated" });
        await _manager.DeleteAsync(Tenant, "recreated");
        await CreateConnectionAsync("recreated");
        await using var replacement = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "recreated" });
        Assert.Equal(original.Version, replacement.Version);
        Assert.False(string.IsNullOrWhiteSpace(replacement.IncarnationId));
        Assert.NotEqual(original.IncarnationId, replacement.IncarnationId);
    }

    [Fact]
    public async Task Metadata_exposes_same_read_identity_and_revision_through_create_find_list_and_update()
    {
        var created = await CreateConnectionAsync("observed");
        Assert.False(string.IsNullOrWhiteSpace(created.IncarnationId));
        Assert.True(created.Version > 0);
        var found = await _manager.FindAsync(Tenant, "observed");
        var listed = Assert.Single(await _operations.ListAsync(Tenant));
        Assert.Equal(created.IncarnationId, found!.IncarnationId);
        Assert.Equal(created.Version, found.Version);
        Assert.Equal(created.IncarnationId, listed.IncarnationId);
        Assert.Equal(created.Version, listed.Version);

        var updated = await _operations.UpdateAsync(Tenant, "observed", new UpdateConnectionRequest { DisplayName = "Changed" });
        Assert.Equal(created.IncarnationId, updated!.IncarnationId);
        Assert.True(updated.Version > created.Version);
        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest
        {
            TenantId = Tenant, Name = "observed"
        });
        Assert.Equal(updated.IncarnationId, resolved.IncarnationId);
        Assert.Equal(updated.Version, resolved.Version);
        var revoked = await _operations.RevokeAsync(Tenant, "observed");
        Assert.Equal(updated.IncarnationId, revoked!.IncarnationId);
        Assert.True(revoked.Version > updated.Version);
        Assert.Equal(revoked.Version, (await _manager.FindAsync(Tenant, "observed"))!.Version);
    }

    [Fact]
    public async Task A_delayed_manager_delete_preserves_the_new_connection_with_the_same_name()
    {
        const string name = "repeated-version";
        var original = await CreateConnectionAsync(name);
        ConnectionMetadata? replacement = null;
        _interceptor.BeforeConditionalDelete = async () =>
        {
            Assert.True(await _manager.DeleteAsync(Tenant, name));
            replacement = await CreateConnectionAsync(name);
        };

        Assert.False(await _manager.DeleteAsync(Tenant, name));

        var current = await _manager.FindAsync(Tenant, name);
        Assert.NotEqual(original.IncarnationId, replacement!.IncarnationId);
        Assert.Equal(original.Version, replacement.Version);
        Assert.Equal(replacement.IncarnationId, current!.IncarnationId);
    }

    [Fact]
    public async Task A_failed_create_leaves_a_replacement_at_its_initial_version()
    {
        const string name = "concurrent-create";
        var store = _scope.ServiceProvider.GetRequiredService<IConnectionStore>();
        _interceptor.BeforeOuterSave = async () =>
        {
            var pending = (await store.FindAsync(Tenant, name))!;
            Assert.True(await store.DeleteAsync(Tenant, name));
            pending.Definition.IncarnationId = "new-creation";
            Assert.True(await store.TryAddAsync(pending));
        };

        await Assert.ThrowsAsync<ConnectionConflictException>(() => CreateConnectionAsync(name));

        var current = await store.FindAsync(Tenant, name);
        Assert.NotNull(current);
        Assert.Equal("new-creation", current.Definition.IncarnationId);
        Assert.Equal(0, current.State.Version);
    }

    [Fact]
    public async Task A_delayed_delete_retries_a_new_version_of_the_original_connection()
    {
        const string name = "newer-version";
        var original = await CreateConnectionAsync(name);
        _interceptor.BeforeConditionalDelete = async () =>
        {
            var updated = await _operations.UpdateAsync(Tenant, name, new UpdateConnectionRequest { DisplayName = "Changed" });
            Assert.Equal(original.IncarnationId, updated!.IncarnationId);
            Assert.True(updated.Version > original.Version);
        };

        Assert.True(await _manager.DeleteAsync(Tenant, name));

        Assert.Equal(2, _interceptor.ConnectionDeleteTokens.Count);
        Assert.Null(await _manager.FindAsync(Tenant, name));
    }


    [Fact]
    public async Task Stale_manager_update_cannot_restore_a_mapping_after_delete_recreate()
    {
        var original = await CreateConnectionAsync("mapping-save-race");
        ConnectionMetadata? replacement = null;
        _interceptor.BeforeOuterSave = async () =>
        {
            await _manager.DeleteAsync(Tenant, "mapping-save-race");
            replacement = await CreateConnectionAsync("mapping-save-race");
        };
        await Assert.ThrowsAsync<ConnectionConflictException>(() => _operations.UpdateAsync(Tenant, "mapping-save-race",
            new UpdateConnectionRequest { DisplayName = "Stale update" }));
        var current = (await _manager.FindAsync(Tenant, "mapping-save-race"))!;
        Assert.Equal(replacement!.IncarnationId, current.IncarnationId);
        Assert.Equal(original.Version, current.Version);
        Assert.NotEqual(original.IncarnationId, current.IncarnationId);
    }

    [Fact]
    public async Task Create_Resolve_AndRejectWrongTypeOrOwner()
    {
        await _secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "api-token",
            Value = "tok-1",
            TypeName = SecretTypeNames.Text
        });

        var created = await _manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "Acme.Api",
            TypeName = ConnectionTypeNames.Http,
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "api-token" }
            }
        });

        Assert.Equal("acme.api", created.Name);
        Assert.Equal(ConnectionOwners.Tenant, created.Owner);
        Assert.Equal(ConnectionManagedBy.Studio, created.ManagedBy);
        Assert.DoesNotContain("tok-1", created.ToString(), StringComparison.Ordinal);

        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest
        {
            TenantId = Tenant,
            Name = "acme.api",
            RequiredType = ConnectionTypeNames.Http
        });
        Assert.Equal("bearer", resolved.AuthScheme, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("tok-1", resolved.ToString(), StringComparison.Ordinal);
        var token = await resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token);
        Assert.Equal("tok-1", token.Reveal());

        var wrongType = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => _resolver.ResolveAsync(new ConnectionResolveRequest
        {
            TenantId = Tenant,
            Name = "acme.api",
            RequiredType = "smtp"
        }).AsTask());
        Assert.Equal(ConnectionFaultCodes.Unavailable, wrongType.Code);

        var owner = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => _resolver.ResolveAsync(new ConnectionResolveRequest
        {
            TenantId = Tenant,
            Name = "acme.api",
            Owner = "user"
        }).AsTask());
        Assert.Equal(ConnectionFaultCodes.OwnerNotSupported, owner.Code);

        await Assert.ThrowsAsync<ArgumentException>(() => _manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "other",
            Owner = "user"
        }));
    }

    [Fact]
    public async Task Create_ExistingSecretMustBeActiveTextAndBelongToTheCurrentTenant()
    {
        await _secrets.CreateAsync("tenant-b", new CreateSecretRequest { Name = "other-tenant-token", Value = "secret" });
        await _secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "rsa-token",
            TypeName = SecretTypeNames.RsaKey,
            Value = "key material"
        });
        await _secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "revoked-token",
            Value = "secret"
        });
        await RevokeSecretAsync("revoked-token");
        await _secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "expired-token",
            Value = "secret",
            ExpiresAt = _clock.GetUtcNow().AddMinutes(-1)
        });

        foreach (var secretName in new[] { "missing-token", "other-tenant-token", "rsa-token", "revoked-token", "expired-token" })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => CreateConnectionAsync($"reject-{secretName}", new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = secretName }
            }));

            Assert.Null(await _manager.FindAsync(Tenant, $"reject-{secretName}"));
        }
    }

    [Fact]
    public async Task Create_RejectsAmbiguousUnknownAndEmptyCredentialSources()
    {
        await _secrets.CreateAsync(Tenant, new CreateSecretRequest { Name = "existing-token", Value = "secret" });

        var invalidSources = new[]
        {
            new ConnectionSecretFieldInput { SourceKind = ConnectionCredentialSourceKinds.Secret },
            new ConnectionSecretFieldInput { ExistingSecretName = "existing-token", Value = "inline" },
            new ConnectionSecretFieldInput { ExistingSecretName = "existing-token", NamedCredentialName = "payments" },
            new ConnectionSecretFieldInput { SourceKind = ConnectionCredentialSourceKinds.NamedCredential, ExistingSecretName = "existing-token" },
            new ConnectionSecretFieldInput { SourceKind = "unregistered", Value = "inline" },
            new ConnectionSecretFieldInput { NamedCredentialName = "payments" },
            new ConnectionSecretFieldInput()
        };

        for (var index = 0; index < invalidSources.Length; index++)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => CreateConnectionAsync($"invalid-source-{index}", new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = invalidSources[index]
            }));
        }
    }

    [Fact]
    public async Task Update_RejectsUnavailableExistingSecretAndKeepsThePreviousCredential()
    {
        await CreateConnectionAsync("update-existing-secret", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { Value = "previous-token" }
        });

        await Assert.ThrowsAsync<ArgumentException>(() => _operations.UpdateAsync(Tenant, "update-existing-secret", new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "missing-token" }
            }
        }));

        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest
        {
            TenantId = Tenant,
            Name = "update-existing-secret"
        });
        Assert.Equal("previous-token", (await resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token)).Reveal());
    }

    [Fact]
    public async Task CreateAndUpdate_RejectNullCredentialFieldInputs()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "null-secret-fields",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
            SecretFields = null!
        }));

        await Assert.ThrowsAsync<ArgumentException>(() => CreateConnectionAsync("null-secret-field-value", new Dictionary<string, ConnectionSecretFieldInput> { ["token"] = null! }));

        await CreateConnectionAsync("null-update-field-value", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { Value = "previous-token" }
        });

        await Assert.ThrowsAsync<ArgumentException>(() => _operations.UpdateAsync(Tenant, "null-update-field-value", new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput> { ["token"] = null! }
        }));
    }

    [Fact]
    public async Task ExistingSecretNamedLikeOwnedSecret_IsNotDeletedWithConnection()
    {
        const string secretName = "connection:prefix-owned:token";

        await _secrets.CreateAsync(Tenant, new CreateSecretRequest { Name = secretName, Value = "external-value" });
        await CreateConnectionAsync("prefix-owned", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = secretName }
        });

        Assert.True(await _manager.DeleteAsync(Tenant, "prefix-owned"));
        Assert.NotNull(await _secrets.FindAsync(Tenant, secretName));
    }

    [Theory]
    [InlineData("connection:another:oauth2-grant")]
    [InlineData(" Connection:Another:OAuth2-Grant ")]
    public async Task The_tokens_of_a_connection_cannot_be_bound_as_a_credential(string secretName)
    {
        await _secrets.CreateAsync(Tenant, new CreateSecretRequest { Name = "connection:another:oauth2-grant", Value = "granted-tokens" });

        await Assert.ThrowsAsync<ArgumentException>(() => CreateConnectionAsync("borrower", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = secretName }
        }));

        // A connection saved before this check existed.
        await _secrets.CreateAsync(Tenant, new CreateSecretRequest { Name = "ordinary", Value = "ordinary-value" });
        await CreateConnectionAsync("borrower", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "ordinary" }
        });
        var connectionStore = _scope.ServiceProvider.GetRequiredService<IConnectionStore>();
        var document = await connectionStore.FindAsync(Tenant, "borrower");
        document!.Definition.SecretFields[HttpConnectionSecretFields.Token].SecretName = secretName;
        await connectionStore.SaveAsync(document);

        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "borrower" });
        await Assert.ThrowsAsync<ConnectionUnavailableException>(() => resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token).AsTask());
    }

    [Fact]
    public async Task Rebind_DoesNotDeleteAnOwnedSecretRetainedByAnotherField()
    {
        const string ownedSecretName = "connection:retained-owned:token";

        await CreateConnectionAsync("retained-owned", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { Value = "owned-value" }
        });
        await _secrets.CreateAsync(Tenant, new CreateSecretRequest { Name = "replacement-token", Value = "replacement-value" });
        await _operations.UpdateAsync(Tenant, "retained-owned", new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                ["extra"] = new() { ExistingSecretName = ownedSecretName }
            }
        });

        await _operations.UpdateAsync(Tenant, "retained-owned", new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "replacement-token" }
            }
        });

        Assert.NotNull(await _secrets.FindAsync(Tenant, ownedSecretName));
        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "retained-owned" });
        Assert.Equal("replacement-value", (await resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token)).Reveal());
    }

    [Fact]
    public async Task Update_RotatesSecretWhenTheStoredFieldProvesItIsOwned()
    {
        await CreateConnectionAsync("owned-rotation", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { Value = "old-value" }
        });
        await _operations.UpdateAsync(Tenant, "owned-rotation", new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "new-value" }
            }
        });

        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "owned-rotation" });
        Assert.Equal("new-value", (await resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token)).Reveal());
    }

    [Fact]
    public async Task Delete_DoesNotDeleteAnOwnedSecretReferencedByAnotherConnection()
    {
        const string ownedSecretName = "connection:reference-owner:token";

        await CreateConnectionAsync("reference-owner", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { Value = "shared-owned-value" }
        });
        await CreateConnectionAsync("reference-consumer", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = ownedSecretName }
        });

        await _secrets.CreateAsync(Tenant, new CreateSecretRequest { Name = "owner-replacement-token", Value = "replacement-value" });
        await _operations.UpdateAsync(Tenant, "reference-owner", new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "owner-replacement-token" }
            }
        });
        Assert.NotNull(await _secrets.FindAsync(Tenant, ownedSecretName));

        Assert.True(await _manager.DeleteAsync(Tenant, "reference-owner"));
        Assert.NotNull(await _secrets.FindAsync(Tenant, ownedSecretName));
        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "reference-consumer" });
        Assert.Equal("shared-owned-value", (await resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token)).Reveal());
    }

    [Fact]
    public async Task InlineSecretWrites_DoNotRotateExternalSecretsAtGeneratedNames()
    {
        await _secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "connection:collision-create:token",
            Value = "external-create-value"
        });
        await Assert.ThrowsAsync<ArgumentException>(() => CreateConnectionAsync("collision-create", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { Value = "attempted-overwrite" }
        }));

        await _secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "connection:collision-update:token",
            Value = "external-update-value"
        });
        await CreateConnectionAsync("collision-update");
        await Assert.ThrowsAsync<ArgumentException>(() => _operations.UpdateAsync(Tenant, "collision-update", new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "attempted-overwrite" }
            }
        }));

        Assert.Equal(1, (await _secrets.FindAsync(Tenant, "connection:collision-create:token"))!.CurrentVersion);
        Assert.Equal(1, (await _secrets.FindAsync(Tenant, "connection:collision-update:token"))!.CurrentVersion);

        await _secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "connection:collision-preflight-create:extra",
            Value = "external-preflight-value"
        });
        await Assert.ThrowsAsync<ArgumentException>(() => CreateConnectionAsync("collision-preflight-create", new Dictionary<string, ConnectionSecretFieldInput>
        {
            ["token"] = new() { Value = "must-not-be-written" },
            ["extra"] = new() { Value = "attempted-overwrite" }
        }));
        Assert.Null(await _secrets.FindAsync(Tenant, "connection:collision-preflight-create:token"));

        await _secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "connection:collision-preflight-update:extra",
            Value = "external-preflight-value"
        });
        await CreateConnectionAsync("collision-preflight-update");
        await Assert.ThrowsAsync<ArgumentException>(() => _operations.UpdateAsync(Tenant, "collision-preflight-update", new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                ["token"] = new() { Value = "must-not-be-written" },
                ["extra"] = new() { Value = "attempted-overwrite" }
            }
        }));
        Assert.Null(await _secrets.FindAsync(Tenant, "connection:collision-preflight-update:token"));
    }

    [Fact]
    public async Task MissingAndRevoked_AreUnavailable()
    {
        var missing = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => _resolver.ResolveAsync(new ConnectionResolveRequest
        {
            TenantId = Tenant,
            Name = "nope"
        }).AsTask());
        Assert.False(missing.IsRetryable);

        await CreateConnectionAsync("soon-gone");
        await _operations.RevokeAsync(Tenant, "soon-gone");
        var revoked = await Assert.ThrowsAsync<ConnectionUnavailableException>(() => _resolver.ResolveAsync(new ConnectionResolveRequest
        {
            TenantId = Tenant,
            Name = "soon-gone"
        }).AsTask());
        Assert.Contains("Revoked", revoked.Message, StringComparison.Ordinal);

        var test = await _operations.TestAsync(Tenant, "soon-gone");
        Assert.False(test.Succeeded);
        Assert.Contains("Revoked", test.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DuplicateCreate_DoesNotOverwriteTheExistingCredential()
    {
        await CreateConnectionAsync("dup", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { Value = "value-a" }
        });

        await Assert.ThrowsAsync<ConnectionConflictException>(() => _manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "dup",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "other.example" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "value-b" }
            }
        }));

        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "dup" });
        Assert.Equal("value-a", (await resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token)).Reveal());
        Assert.Equal("api.example", resolved.Settings[HttpConnectionSettingKeys.AllowedHosts]);
    }

    [Fact]
    public async Task Update_KeepsPreviousSecretFieldsWhenTheInputCarriesNoNewValue()
    {
        await CreateConnectionAsync("keep-fields", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { Value = "value-keep" }
        });

        await _operations.UpdateAsync(Tenant, "keep-fields", new UpdateConnectionRequest
        {
            DisplayName = "Kept",
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new()
            }
        });

        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "keep-fields" });
        Assert.Equal("value-keep", (await resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token)).Reveal());
        var metadata = await _manager.FindAsync(Tenant, "keep-fields");
        Assert.Equal("Kept", metadata!.DisplayName);
    }

    [Fact]
    public async Task HttpCreate_RequiresBaseUrlOrAllowedHosts()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "no-hosts",
            AuthScheme = HttpAuthSchemes.Bearer,
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "tok" }
            }
        }));
    }

    [Fact]
    public async Task CreateAndUpdate_RejectSettingKeysTheTypeAndSchemeDoNotDeclare()
    {
        // #3138: a made-up key such as "token" must not carry a credential into unredacted settings.
        var create = await Assert.ThrowsAsync<ArgumentException>(() => _manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "undeclared-key",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string>
            {
                [HttpConnectionSettingKeys.AllowedHosts] = "api.example",
                ["token"] = "undeclared-key-secret-sentinel"
            },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "tok" }
            }
        }));
        Assert.Equal("settings", create.ParamName);
        Assert.Contains("'token'", create.Message);
        Assert.Contains(HttpConnectionSettingKeys.BaseUrl, create.Message);
        Assert.DoesNotContain("undeclared-key-secret-sentinel", create.Message);
        Assert.Null(await _manager.FindAsync(Tenant, "undeclared-key"));

        // A non-sensitive field of another scheme is undeclared for this one: bearer has no username.
        await Assert.ThrowsAsync<ArgumentException>(() => _manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "other-scheme-key",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string>
            {
                [HttpConnectionSettingKeys.AllowedHosts] = "api.example",
                [HttpConnectionSettingKeys.Username] = "alice"
            },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "tok" }
            }
        }));

        await CreateConnectionAsync("undeclared-key-on-update");
        var update = await Assert.ThrowsAsync<ArgumentException>(() => _operations.UpdateAsync(Tenant, "undeclared-key-on-update", new UpdateConnectionRequest
        {
            Settings = new Dictionary<string, string>
            {
                [HttpConnectionSettingKeys.AllowedHosts] = "api.example",
                ["apiKey"] = "update-secret-sentinel"
            }
        }));
        Assert.Equal("settings", update.ParamName);
        Assert.DoesNotContain("update-secret-sentinel", update.Message);
        var kept = await _manager.FindAsync(Tenant, "undeclared-key-on-update");
        Assert.False(kept!.Settings.ContainsKey("apiKey"));
    }

    [Fact]
    public async Task CreateAndUpdate_RejectUrlSettingsThatCarryUserInfo()
    {
        var create = await Assert.ThrowsAsync<ArgumentException>(() => _manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "url-credentials",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.BaseUrl] = "https://alice:url-secret-sentinel@api.example/v1" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "tok" }
            }
        }));
        Assert.Equal("settings", create.ParamName);
        Assert.Contains($"'{HttpConnectionSettingKeys.BaseUrl}'", create.Message);
        Assert.Contains("credentials", create.Message);
        Assert.DoesNotContain("url-secret-sentinel", create.Message);
        Assert.Null(await _manager.FindAsync(Tenant, "url-credentials"));

        // A user name alone is user info too.
        await Assert.ThrowsAsync<ArgumentException>(() => _manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "url-username",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.BaseUrl] = "https://alice@api.example/" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "tok" }
            }
        }));

        await CreateConnectionAsync("url-credentials-on-update");
        var update = await Assert.ThrowsAsync<ArgumentException>(() => _operations.UpdateAsync(Tenant, "url-credentials-on-update", new UpdateConnectionRequest
        {
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.BaseUrl] = "https://bob:update-url-secret-sentinel@api.example/" }
        }));
        Assert.Equal("settings", update.ParamName);
        Assert.DoesNotContain("update-url-secret-sentinel", update.Message);
        var kept = await _manager.FindAsync(Tenant, "url-credentials-on-update");
        Assert.False(kept!.Settings.ContainsKey(HttpConnectionSettingKeys.BaseUrl));
    }

    [Fact]
    public async Task CreateAndUpdate_AcceptDeclaredTypeAndSchemeSettingsInAnyCasing()
    {
        // Type settings, the scheme's non-sensitive fields, and a URL without user info are all valid.
        var created = await _manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "declared-settings",
            AuthScheme = HttpAuthSchemes.ApiKey,
            Settings = new Dictionary<string, string>
            {
                [HttpConnectionSettingKeys.BaseUrl] = "https://api.example/v1?client=elsa#fragment",
                ["AllowedHosts"] = "api.example, backup.example",
                [HttpConnectionSettingKeys.AllowInsecureHttp] = "false",
                [HttpConnectionSettingKeys.ApiKeyPlacement] = ApiKeyPlacements.Header,
                [HttpConnectionSettingKeys.ApiKeyHeaderName] = "X-Api-Key"
            },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.ApiKey] = new() { Value = "key" }
            }
        });
        Assert.Equal(5, created.Settings.Count);

        var updated = await _operations.UpdateAsync(Tenant, "declared-settings", new UpdateConnectionRequest
        {
            Settings = new Dictionary<string, string>
            {
                [HttpConnectionSettingKeys.AllowedHosts] = "api.example",
                [HttpConnectionSettingKeys.ApiKeyPlacement] = ApiKeyPlacements.Query,
                [HttpConnectionSettingKeys.ApiKeyQueryName] = "api_key"
            }
        });
        Assert.Equal(ApiKeyPlacements.Query, updated!.Settings[HttpConnectionSettingKeys.ApiKeyPlacement]);

        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "declared-settings" });
        Assert.True(resolved.Hosts.Allows(new Uri("https://api.example/resource")));
    }

    [Fact]
    public async Task Resolve_UsesBaseUrlHostWhenAllowedHostsIsOmitted()
    {
        await _manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "from-base",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.BaseUrl] = "https://api.example/v1" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "tok" }
            }
        });

        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "from-base" });
        Assert.True(resolved.Hosts.Allows(new Uri("https://api.example/resource")));
        Assert.False(resolved.Hosts.Allows(new Uri("https://evil.example/resource")));
    }

    [Fact]
    public async Task NamedCredential_ResolvesFromConfiguration()
    {
        await _manager.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = "payments",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "pay.example" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new()
                {
                    SourceKind = ConnectionCredentialSourceKinds.NamedCredential,
                    NamedCredentialName = "payments"
                }
            }
        });

        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "payments" });
        Assert.Equal("cfg-token", (await resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token)).Reveal());
    }

    [Fact]
    public void HttpType_SupportsApiKeyBasicBearer_AndOAuthCanPlugIn()
    {
        var types = _provider.GetRequiredService<IConnectionTypeRegistry>();
        var schemes = _provider.GetRequiredService<IAuthenticationSchemeRegistry>();
        var http = types.Find(ConnectionTypeNames.Http)!;
        Assert.Contains(HttpAuthSchemes.ApiKey, http.Descriptor.SupportedSchemes);
        Assert.Contains(HttpAuthSchemes.Basic, http.Descriptor.SupportedSchemes);
        Assert.Contains(HttpAuthSchemes.Bearer, http.Descriptor.SupportedSchemes);
        Assert.NotNull(schemes.Find(HttpAuthSchemes.Bearer));
        Assert.Null(schemes.Find("oauth2"));
        Assert.Contains(_provider.GetServices<IAuthenticationSchemeProvider>(), _ => true);
        Assert.Contains(_provider.GetServices<IHttpRequestAuthenticator>(), _ => true);
    }

    [Fact]
    public async Task Create_CleansUpOwnedSecretsWhenALaterFieldFails()
    {
        var creates = 0;
        var outage = new InvalidOperationException("Simulated secret create failure.");
        _secretHooks.OnCreate = _ => ++creates >= 2 ? outage : null;

        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => CreateConnectionAsync("partial", new Dictionary<string, ConnectionSecretFieldInput>
        {
            ["token"] = new() { Value = "first" },
            ["extra"] = new() { Value = "second" }
        }));

        Assert.Same(outage, failure.InnerException);
        Assert.Null(await _manager.FindAsync(Tenant, "partial"));
        Assert.Null(await _secrets.FindAsync(Tenant, "connection:partial:token"));
        Assert.Null(await _secrets.FindAsync(Tenant, "connection:partial:extra"));
    }

    [Fact]
    public async Task Create_RollbackRunsUncancelledAndRemovesTheRowWhenOnlyTheSecretDeleteFails()
    {
        using var cancellation = new CancellationTokenSource();
        var creates = 0;
        var outage = new InvalidOperationException("Simulated secret create failure.");
        var deleteFault = new TimeoutException("Simulated secret delete outage.");
        _secretHooks.OnCreate = _ =>
        {
            if (++creates < 2)
                return null;
            cancellation.Cancel();
            return outage;
        };
        _secretHooks.OnDelete = _ => deleteFault;

        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => _manager.CreateAsync(
            Tenant, BearerConnection("rollback-secret", InlineFields(("token", "first"), ("extra", "second"))), cancellation.Token));

        // The create's own failure is reported, and the row is gone although the secret delete failed.
        Assert.Same(outage, failure.InnerException);
        Assert.Null(await _manager.FindAsync(Tenant, "rollback-secret"));
        Assert.NotNull(await _secrets.FindAsync(Tenant, "connection:rollback-secret:token"));
        Assert.Contains(_logger.Entries, entry => entry.Exception == deleteFault && entry.Message.Contains("connection:rollback-secret:token"));
        // The caller cancelled mid-create. Pending cleanup has no request token or general delete authority.
        Assert.Equal(1, _secretHooks.Rollbacks);
        Assert.Empty(_secretHooks.DeleteTokens);
        Assert.NotEmpty(_interceptor.ConnectionDeleteTokens);
        Assert.All(_interceptor.ConnectionDeleteTokens, token => Assert.False(token.CanBeCanceled));
    }

    [Fact]
    public async Task Create_RollbackStillDeletesTheSecretsWhenTheRowDeleteFailsAndReportsTheOriginalFailure()
    {
        var creates = 0;
        var outage = new InvalidOperationException("Simulated secret create failure.");
        var rowFault = new IOException("Simulated connection store outage.");
        _secretHooks.OnCreate = _ => ++creates >= 2 ? outage : null;
        _interceptor.OnConnectionDelete = () => rowFault;

        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() =>
            CreateConnectionAsync("rollback-row", InlineFields(("token", "first"), ("extra", "second"))));

        Assert.Same(outage, failure.InnerException);
        Assert.Null(await _secrets.FindAsync(Tenant, "connection:rollback-row:token"));
        Assert.Contains(_logger.Entries, entry => entry.Exception == rowFault && entry.Message.Contains("rollback-row"));
    }

    [Fact]
    public async Task Create_RetriedAfterAFailureOnALaterFieldSucceeds()
    {
        var creates = 0;
        var outage = new InvalidOperationException("Simulated secret create failure.");
        _secretHooks.OnCreate = _ => ++creates == 2 ? outage : null;
        var fields = InlineFields(("token", "first"), ("extra", "second"));
        await Assert.ThrowsAsync<ConnectionStoreException>(() => CreateConnectionAsync("retried", fields));

        // The rollback deleted the first field's secret, which frees its name, so the retry writes both fields.
        await CreateConnectionAsync("retried", fields);

        Assert.Equal("first", await RevealAsync("retried"));
        Assert.NotNull(await _secrets.FindAsync(Tenant, "connection:retried:extra"));
    }

    [Fact]
    public async Task Update_WritesAnInlineValueUnderTheNameOfADeletedSecret()
    {
        await CreateConnectionAsync("freed-name");
        await CreateSecretAsync("connection:freed-name:token", "stale");
        await _secrets.DeleteAsync(Tenant, "connection:freed-name:token");

        await _operations.UpdateAsync(Tenant, "freed-name", new UpdateConnectionRequest
        {
            SecretFields = TokenValue("fresh")
        });

        Assert.Equal("fresh", await RevealAsync("freed-name"));
    }

    [Fact]
    public async Task CreateAndUpdate_ReportAnOwnedSecretNameTakenByAConcurrentWriterLikeTheManagedNameCheck()
    {
        // The preflight read misses the secret a concurrent writer is creating.
        await CreateSecretAsync("connection:raced-create:token", "external-value");
        _secretHooks.HideFind = name => name == "connection:raced-create:token";
        var created = await Record.ExceptionAsync(() => CreateConnectionAsync("raced-create", TokenValue("mine")));
        Assert.IsType<ArgumentException>(created);
        Assert.Null(await _manager.FindAsync(Tenant, "raced-create"));

        _secretHooks.HideFind = null;
        await CreateConnectionAsync("raced-update");
        await CreateSecretAsync("connection:raced-update:token", "external-value");
        _secretHooks.HideFind = name => name == "connection:raced-update:token";
        var updated = await Record.ExceptionAsync(() => _operations.UpdateAsync(Tenant, "raced-update", new UpdateConnectionRequest
        {
            SecretFields = TokenValue("mine")
        }));
        Assert.IsType<ArgumentException>(updated);

        _secretHooks.HideFind = null;
        Assert.Equal(1, (await _secrets.FindAsync(Tenant, "connection:raced-create:token"))!.CurrentVersion);
        Assert.Equal(1, (await _secrets.FindAsync(Tenant, "connection:raced-update:token"))!.CurrentVersion);
    }

    [Theory]
    [InlineData("missing-store", SecretTypeNames.Text)]
    [InlineData(SecretStoreNames.Encrypted, "missing-type")]
    [InlineData(SecretStoreNames.Encrypted, ConfigurationOnlyTextType.Name)]
    public async Task Create_DoesNotReportASecretStoreMisconfigurationAsRetryable(string storeName, string typeName)
    {
        // The real secret manager refuses the owned secret's store or type; only the request is redirected to it.
        _secretHooks.RewriteCreate = request => new CreateSecretRequest
        {
            Name = request.Name,
            DisplayName = request.DisplayName,
            TypeName = typeName,
            StoreName = storeName,
            Value = request.Value,
            Tags = request.Tags
        };

        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => CreateConnectionAsync("misconfigured", TokenValue("value")));

        Assert.IsType<SecretStoreConfigurationException>(failure.InnerException);
        Assert.Contains("will not help", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Retry;", failure.Message, StringComparison.Ordinal);
        Assert.Null(await _manager.FindAsync(Tenant, "misconfigured"));
        AssertLoggedError(failure, "create", retryable: false);
    }

    public static TheoryData<Exception> ProgrammerErrors() => new()
    {
        new NullReferenceException(),
        new InvalidCastException(),
        new NotImplementedException(),
        new NotSupportedException(),
        new ObjectDisposedException("secret store")
    };

    [Theory]
    [MemberData(nameof(ProgrammerErrors))]
    public async Task CreateAndUpdate_LetAProgrammerErrorPropagateUnwrapped(Exception bug)
    {
        _secretHooks.OnCreate = _ => bug;
        Assert.Same(bug, await Record.ExceptionAsync(() => CreateConnectionAsync("bug-create", TokenValue("value"))));
        Assert.Null(await _manager.FindAsync(Tenant, "bug-create"));

        _secretHooks.OnCreate = null;
        await CreateConnectionAsync("bug-update");
        _secretHooks.OnCreate = _ => bug;
        Assert.Same(bug, await Record.ExceptionAsync(() => _operations.UpdateAsync(Tenant, "bug-update", new UpdateConnectionRequest
        {
            SecretFields = TokenValue("value")
        })));
    }

    [Fact]
    public async Task Create_LogsTheStoreFailureItWrapsAtError()
    {
        var outage = new IOException("Simulated connection store outage.");
        _interceptor.BeforeOuterSave = () => Task.FromException(outage);

        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => CreateConnectionAsync("logged-create"));

        Assert.Same(outage, failure.InnerException);
        AssertLoggedError(failure, "create");
    }

    [Fact]
    public async Task Rebind_DeletesThePreviousOwnedSecret()
    {
        await CreateConnectionAsync("rebind", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { Value = "owned-value" }
        });
        await _secrets.CreateAsync(Tenant, new CreateSecretRequest
        {
            Name = "shared-token",
            Value = "shared-value",
            TypeName = SecretTypeNames.Text
        });

        await _operations.UpdateAsync(Tenant, "rebind", new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "shared-token" }
            }
        });

        Assert.Null(await _secrets.FindAsync(Tenant, "connection:rebind:token"));
        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "rebind" });
        Assert.Equal("shared-value", (await resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token)).Reveal());
    }

    [Fact]
    public async Task Editing_and_rotating_the_original_secret_keeps_the_connection_linked()
    {
        const string connectionName = "edited";
        const string secretName = "connection:edited:token";
        await CreateConnectionAsync(connectionName, TokenValue("original"));

        var edited = await _secrets.UpdateAsync(Tenant, secretName, "New label");
        Assert.Equal("New label", edited.DisplayName);
        Assert.Equal("original", await RevealAsync(connectionName));

        var rotated = await _secrets.RotateAsync(Tenant, secretName, new RotateSecretRequest { Value = "rotated" });
        Assert.Equal(edited.Id, rotated.Id);
        Assert.Equal("rotated", await RevealAsync(connectionName));
    }

    [Fact]
    public async Task A_managed_field_stops_resolving_when_its_name_is_reused()
    {
        const string connectionName = "managed-link";
        const string secretName = "connection:managed-link:token";
        await CreateConnectionAsync(connectionName, TokenValue("original"));
        var request = new ConnectionResolveRequest { TenantId = Tenant, Name = connectionName };
        await using var earlier = await _resolver.ResolveAsync(request);
        Assert.True(await _secrets.DeleteAsync(Tenant, secretName));
        await CreateSecretAsync(secretName, "replacement");

        await using var latest = await _resolver.ResolveAsync(request);
        await Assert.ThrowsAsync<ConnectionUnavailableException>(
            () => earlier.GetSensitiveAsync(HttpConnectionSecretFields.Token).AsTask());
        await Assert.ThrowsAsync<ConnectionUnavailableException>(
            () => latest.GetSensitiveAsync(HttpConnectionSecretFields.Token).AsTask());
    }

    [Fact]
    public async Task Relinking_a_replacement_allows_use_without_transferring_ownership()
    {
        const string connectionName = "relinked";
        const string secretName = "connection:relinked:token";
        await CreateConnectionAsync(connectionName, TokenValue("original"));
        Assert.True(await _secrets.DeleteAsync(Tenant, secretName));
        var replacement = await CreateSecretAsync(secretName, "replacement");

        await _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = $"  {secretName.ToUpperInvariant()}  " }
            }
        });

        var connectionStore = _scope.ServiceProvider.GetRequiredService<IConnectionStore>();
        var stored = await connectionStore.FindAsync(Tenant, connectionName);
        Assert.NotNull(stored);
        Assert.False(stored.Definition.SecretFields[HttpConnectionSecretFields.Token].IsOwnedSecret);
        Assert.Equal("replacement", await RevealAsync(connectionName));
        Assert.True(await _manager.DeleteAsync(Tenant, connectionName));
        Assert.Equal(replacement.Id, (await _secrets.FindAsync(Tenant, secretName))?.Id);
    }

    [Fact]
    public async Task An_external_name_reference_still_follows_the_current_value()
    {
        const string secretName = "shared-value";
        await CreateSecretAsync(secretName, "original");
        await CreateConnectionAsync("by-name", new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = secretName }
        });
        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = "by-name" });
        Assert.True(await _secrets.DeleteAsync(Tenant, secretName));
        await CreateSecretAsync(secretName, "current");

        var value = await resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token);
        Assert.Equal("current", value.Reveal());
    }

    [Fact]
    public async Task Update_SelectingTheSameOwnedSecretRetainsProvenanceAndConnectionDeleteCleansIt()
    {
        var connectionStore = _scope.ServiceProvider.GetRequiredService<IConnectionStore>();
        const string connectionName = "owned-rebind";
        const string secretName = "connection:owned-rebind:token";

        await CreateConnectionAsync(connectionName, new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { Value = "owned-value" }
        });

        await _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = $"  {secretName.ToUpperInvariant()}  " }
            }
        });

        var stored = await connectionStore.FindAsync(Tenant, connectionName);
        var token = stored!.Definition.SecretFields[HttpConnectionSecretFields.Token];
        Assert.True(token.IsOwnedSecret);
        Assert.Equal(secretName, token.SecretName?.Trim(), StringComparer.OrdinalIgnoreCase);

        Assert.True(await _manager.DeleteAsync(Tenant, connectionName));
        Assert.Null(await _secrets.FindAsync(Tenant, secretName));
    }

    [Fact]
    public async Task DeleteThenRecreateWithAnInlineValue_CreatesAFreshOwnedSecret()
    {
        const string connectionName = "recreated";
        const string ownedSecretName = "connection:recreated:token";

        await CreateConnectionAsync(connectionName, TokenValue("first-value"));
        var firstSecretId = (await _secrets.FindAsync(Tenant, ownedSecretName))!.Id;
        Assert.True(await _manager.DeleteAsync(Tenant, connectionName));
        Assert.Null(await _secrets.FindAsync(Tenant, ownedSecretName));

        await CreateConnectionAsync(connectionName, TokenValue("second-value"));

        var ownedSecret = (await _secrets.FindAsync(Tenant, ownedSecretName))!;
        Assert.NotEqual(firstSecretId, ownedSecret.Id);
        Assert.Equal(1, ownedSecret.CurrentVersion);
        Assert.Equal("second-value", await RevealAsync(connectionName));
    }

    [Fact]
    public async Task Create_RollbackKeepsAConnectionAnotherRequestSavedSince()
    {
        const string connectionName = "replaced-mid-create";
        var connectionStore = _scope.ServiceProvider.GetRequiredService<IConnectionStore>();
        var outage = new IOException("Simulated secret store outage.");
        // While this create writes its second field, another request deletes the row and saves a connection of its own.
        _secretHooks.OnCreate = name =>
        {
            if (!name.EndsWith(":extra", StringComparison.Ordinal))
                return null;
            ReplaceConnection(connectionStore, connectionName);
            return outage;
        };

        await Assert.ThrowsAsync<ConnectionStoreException>(() =>
            CreateConnectionAsync(connectionName, InlineFields(("token", "first"), ("extra", "second"))));

        var survivor = await connectionStore.FindAsync(Tenant, connectionName);
        Assert.Equal("Saved by another request", survivor!.Definition.DisplayName);
        Assert.Null(await _secrets.FindAsync(Tenant, "connection:replaced-mid-create:token"));
    }

    [Fact]
    public async Task Create_LosingItsSaveToAConcurrentUpdateKeepsTheUpdatedConnection()
    {
        // An update wins between the create's add and its save (#2855 item 2.1); the create's rollback must not delete it.
        _interceptor.BeforeOuterSave = ConcurrentDisplayNameUpdate("updated-mid-create");

        await Assert.ThrowsAsync<ConnectionConflictException>(() => CreateConnectionAsync("updated-mid-create", TokenValue("value")));

        Assert.Equal("Concurrent update", (await _manager.FindAsync(Tenant, "updated-mid-create"))!.DisplayName);
        // The update saved the row before the create wrote its credential, so nothing references the create's secret.
        Assert.Null(await _secrets.FindAsync(Tenant, "connection:updated-mid-create:token"));
    }

    [Fact]
    public async Task Create_KeepsAConnectionWhoseSaveCommittedBeforeTheStoreFailed()
    {
        _interceptor.AfterOuterSave = () => Task.FromException(new IOException("Simulated failure after the commit."));

        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => CreateConnectionAsync("committed-create", TokenValue("value")));

        // Not confirmed saved, and the rollback keeps what the committed row references.
        Assert.Contains("may not have been created", failure.Message, StringComparison.Ordinal);
        Assert.Equal("value", await RevealAsync("committed-create"));
    }

    [Fact]
    public async Task Create_PreservesRawWhitespaceInNonblankInlineSecretValues()
    {
        const string connectionName = "raw-credential";
        const string inputValue = "  raw value with surrounding spaces  ";

        await CreateConnectionAsync(connectionName, new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { Value = inputValue }
        });

        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = connectionName });
        Assert.Equal(inputValue, (await resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token)).Reveal());
    }

    [Fact]
    public async Task Update_ConflictDuringCredentialRebindKeepsPersistedOwnedSecretActive()
    {
        await CreateConnectionAsync("rebind-conflict", TokenValue("previous-value"));
        await CreateSecretAsync("replacement-token", "replacement-value");

        _interceptor.BeforeOuterSave = ConcurrentDisplayNameUpdate("rebind-conflict");
        await Assert.ThrowsAsync<ConnectionConflictException>(() => _operations.UpdateAsync(Tenant, "rebind-conflict", new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "replacement-token" }
            }
        }));

        var oldSecret = await _secrets.FindAsync(Tenant, "connection:rebind-conflict:token");
        Assert.NotNull(oldSecret);
        Assert.Equal(SecretStatus.Active, oldSecret.Status);
        Assert.Equal("previous-value", await RevealAsync("rebind-conflict"));
    }

    [Fact]
    public async Task Update_LosingTheSaveLeavesTheOwnedSecretValueUnchanged()
    {
        const string connectionName = "rotation-conflict";
        const string consumerName = "rotation-conflict-consumer";
        await CreateConnectionAsync(connectionName, TokenValue("previous-value"));
        await CreateConnectionAsync(consumerName, new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "connection:rotation-conflict:token" }
        });

        _interceptor.BeforeOuterSave = ConcurrentDisplayNameUpdate(connectionName);
        await Assert.ThrowsAsync<ConnectionConflictException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = TokenValue("losing-value")
        }));

        Assert.Equal("previous-value", await RevealAsync(connectionName));
        Assert.Equal("previous-value", await RevealAsync(consumerName));
        var secret = await _secrets.FindAsync(Tenant, "connection:rotation-conflict:token");
        Assert.Equal(SecretStatus.Active, secret!.Status);
        Assert.Equal(1, secret.CurrentVersion);
    }

    [Fact]
    public async Task Update_SaveFailureOtherThanAConflictKeepsStoredValuesAndRemovesTheSecretsItCreated()
    {
        const string connectionName = "save-outage";
        await CreateConnectionAsync(connectionName, InlineFields((HttpConnectionSecretFields.Token, "previous-value"), ("secondary", "secondary-value")));
        await CreateSecretAsync("save-outage-replacement", "replacement-value");

        // The interceptor fails before the inner save, so nothing is stored. A field moving to a new inline secret has
        // already created it, and the rollback deletes it because no stored connection references it; the secrets the
        // stored connection resolves are kept, and rotations of them wait for the save.
        _interceptor.BeforeOuterSave = () => Task.FromException(new InvalidOperationException("Simulated store outage."));
        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "unsaved-value" },
                ["secondary"] = new() { ExistingSecretName = "save-outage-replacement" },
                ["extra"] = new() { Value = "extra-value" }
            }
        }));

        Assert.Equal("Simulated store outage.", failure.InnerException!.Message);
        Assert.Equal(connectionName, failure.ConnectionName);
        Assert.Equal("previous-value", await RevealAsync(connectionName));
        Assert.Equal(1, (await _secrets.FindAsync(Tenant, "connection:save-outage:token"))!.CurrentVersion);
        Assert.NotNull(await _secrets.FindAsync(Tenant, "connection:save-outage:secondary"));
        Assert.Null(await _secrets.FindAsync(Tenant, "connection:save-outage:extra"));
        AssertLoggedError(failure, "update");
    }

    [Fact]
    public async Task Update_LosingTheSaveRemovesTheSecretItCreatedSoARetrySucceeds()
    {
        const string connectionName = "lost-new-field";
        await CreateConnectionAsync(connectionName, TokenValue("previous-value"));
        var update = new UpdateConnectionRequest { SecretFields = InlineFields(("extra", "extra-value")) };

        _interceptor.BeforeOuterSave = ConcurrentDisplayNameUpdate(connectionName);
        await Assert.ThrowsAsync<ConnectionConflictException>(() => _operations.UpdateAsync(Tenant, connectionName, update));
        Assert.Null(await _secrets.FindAsync(Tenant, "connection:lost-new-field:extra"));

        await _operations.UpdateAsync(Tenant, connectionName, update);

        Assert.Contains("extra", (await _manager.FindAsync(Tenant, connectionName))!.SecretFieldNames);
    }

    [Fact]
    public async Task Update_KeepsTheSecretItCreatedWhenTheSaveCommittedBeforeTheStoreFailed()
    {
        const string connectionName = "committed-update";
        await CreateConnectionAsync(connectionName);

        _interceptor.AfterOuterSave = () => Task.FromException(new IOException("Simulated failure after the commit."));
        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = TokenValue("committed-value")
        }));

        Assert.Contains("may not have been updated", failure.Message, StringComparison.Ordinal);
        Assert.Equal("committed-value", await RevealAsync(connectionName));
    }

    [Fact]
    public async Task Update_DoesNotOverwriteAValueRotatedAfterItsSave()
    {
        const string connectionName = "rotated-after-save";
        await CreateConnectionAsync(connectionName, TokenValue("previous-value"));

        _interceptor.AfterOuterSave = RotateConcurrently("connection:rotated-after-save:token");
        await Assert.ThrowsAsync<ConnectionConflictException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = TokenValue("stale-value")
        }));

        Assert.Equal("concurrent-value", await RevealAsync(connectionName));
    }

    [Fact]
    public async Task Update_CleansUpReplacedOwnedSecretsWhenARotationConflictsAfterItsSave()
    {
        const string connectionName = "conflict-cleanup";
        await CreateConnectionAsync(connectionName, InlineFields((HttpConnectionSecretFields.Token, "previous-value"), ("secondary", "secondary-value")));
        await CreateSecretAsync("conflict-cleanup-replacement", "replacement-value");

        _interceptor.AfterOuterSave = RotateConcurrently("connection:conflict-cleanup:token");
        await Assert.ThrowsAsync<ConnectionConflictException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "stale-value" },
                ["secondary"] = new() { ExistingSecretName = "conflict-cleanup-replacement" }
            }
        }));

        // The save committed, so the secret it stopped referencing must not be left Active and unreferenced.
        Assert.Null(await _secrets.FindAsync(Tenant, "connection:conflict-cleanup:secondary"));
    }

    [Fact]
    public async Task Update_RotatesTheOtherFieldsWhenOneRotationConflicts()
    {
        const string connectionName = "partial-rotation";
        await CreateConnectionAsync(connectionName, InlineFields((HttpConnectionSecretFields.Token, "previous-value"), ("secondary", "secondary-previous")));

        _interceptor.AfterOuterSave = RotateConcurrently("connection:partial-rotation:token");
        var conflict = await Assert.ThrowsAsync<ConnectionConflictException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = InlineFields((HttpConnectionSecretFields.Token, "stale-value"), ("secondary", "secondary-new"))
        }));

        Assert.Equal("concurrent-value", await RevealAsync(connectionName));
        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = connectionName });
        Assert.Equal("secondary-new", (await resolved.GetSensitiveAsync("secondary")).Reveal());
        Assert.Contains($"'{HttpConnectionSecretFields.Token}'", conflict.Message);
        Assert.DoesNotContain("'secondary'", conflict.Message);
    }

    [Fact]
    public async Task Update_NamesTheConflictedFieldsWhenAnotherFieldFaults()
    {
        const string connectionName = "fault-and-conflict";
        await CreateConnectionAsync(connectionName, InlineFields((HttpConnectionSecretFields.Token, "previous-value"), ("secondary", "secondary-previous")));

        _interceptor.AfterOuterSave = RotateConcurrently("connection:fault-and-conflict:token");
        var simulated = new IOException("Simulated secret store outage.");
        _secretHooks.OnRotate = name => name.EndsWith(":secondary", StringComparison.Ordinal) ? simulated : null;
        var failure = await Assert.ThrowsAsync<ConnectionCredentialWriteException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = InlineFields((HttpConnectionSecretFields.Token, "stale-value"), ("secondary", "secondary-new"))
        }));

        // The fault outranks the conflict (no 409), yet both unwritten fields are named.
        Assert.Same(simulated, failure.InnerException);
        Assert.Equal(["secondary", HttpConnectionSecretFields.Token], failure.FieldNames.Order());
        Assert.Contains($"'{HttpConnectionSecretFields.Token}'", failure.Message);
        Assert.Contains("'secondary'", failure.Message);
    }

    [Fact]
    public async Task Update_KeepsEveryFaultWhenSeveralFieldsFail()
    {
        const string connectionName = "two-faults";
        await CreateConnectionAsync(connectionName, InlineFields((HttpConnectionSecretFields.Token, "previous-value"), ("secondary", "secondary-previous")));

        var tokenFault = new IOException("Simulated token outage.");
        var secondaryFault = new TimeoutException("Simulated secondary outage.");
        _secretHooks.OnRotate = name => name.EndsWith(":secondary", StringComparison.Ordinal) ? secondaryFault : tokenFault;
        var failure = await Assert.ThrowsAsync<ConnectionCredentialWriteException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = InlineFields((HttpConnectionSecretFields.Token, "new-value"), ("secondary", "secondary-new"))
        }));

        // The later fault is not lost behind the first one: both travel as the inner exception, which is logged.
        var inner = Assert.IsType<AggregateException>(failure.InnerException);
        Assert.Equal([tokenFault, secondaryFault], inner.InnerExceptions);
        AssertLoggedError(failure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_provider_fault_stays_a_fault_with_or_without_a_concurrent_rotation(bool concurrentRotation)
    {
        const string connectionName = "provider-fault";
        const string secretName = "connection:provider-fault:token";
        await CreateConnectionAsync(connectionName, TokenValue("previous-value"));
        var rotate = RotateConcurrently(secretName);
        var failure = new InvalidOperationException("Simulated rotation failure.");
        _interceptor.AfterOuterSave = async () =>
        {
            if (concurrentRotation)
                await rotate();
            _secretHooks.OnRotate = _ => failure;
        };

        var exception = await Assert.ThrowsAsync<ConnectionCredentialWriteException>(() =>
            _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest { SecretFields = TokenValue("new-value") }));

        Assert.Same(failure, exception.InnerException);
        Assert.Equal([HttpConnectionSecretFields.Token], exception.FieldNames);
    }

    [Fact]
    public async Task Replacing_a_revoked_credential_cannot_overwrite_a_concurrent_rotation()
    {
        const string connectionName = "revoked-changed";
        const string secretName = "connection:revoked-changed:token";
        await CreateConnectionAsync(connectionName, TokenValue("previous-value"));
        await RevokeSecretAsync(secretName);
        _interceptor.AfterOuterSave = RotateConcurrently(secretName);

        var conflict = await Assert.ThrowsAsync<ConnectionConflictException>(() =>
            _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest { SecretFields = TokenValue("stale-value") }));

        Assert.Contains($"'{HttpConnectionSecretFields.Token}'", conflict.Message);
        Assert.Equal("concurrent-value", await RevealAsync(connectionName));
    }

    [Fact]
    public async Task Expiry_during_the_connection_save_does_not_prevent_replacement()
    {
        const string connectionName = "expires-during-save";
        await CreateConnectionAsync(connectionName, TokenValue("initial-value"));
        await _secrets.RotateAsync(Tenant, "connection:expires-during-save:token", new RotateSecretRequest
        {
            Value = "expiring-value",
            ExpiresAt = _clock.GetUtcNow().AddMinutes(1)
        });
        _interceptor.AfterOuterSave = () =>
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            return Task.CompletedTask;
        };

        await _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest { SecretFields = TokenValue("new-value") });

        Assert.Equal("new-value", await RevealAsync(connectionName));
    }

    [Fact]
    public async Task A_concurrent_edit_conflicts_even_when_the_credential_version_and_timestamp_match()
    {
        const string connectionName = "metadata-change";
        const string secretName = "connection:metadata-change:token";
        await CreateConnectionAsync(connectionName, TokenValue("previous-value"));
        await _secrets.UpdateAsync(Tenant, secretName, "Before");
        _interceptor.AfterOuterSave = () => _secrets.UpdateAsync(Tenant, secretName, "After");

        await Assert.ThrowsAsync<ConnectionConflictException>(() =>
            _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest { SecretFields = TokenValue("stale-value") }));

        Assert.Equal("previous-value", await RevealAsync(connectionName));
        Assert.Equal("After", (await _secrets.FindAsync(Tenant, secretName))!.DisplayName);
    }

    [Fact]
    public async Task Update_CleansUpEveryReplacedSecretAndSurfacesTheRotationFailureWhenCleanupThrowsToo()
    {
        const string connectionName = "cleanup-after-failure";
        await CreateConnectionAsync(connectionName, InlineFields(
            (HttpConnectionSecretFields.Token, "previous-value"), ("first", "first-value"), ("second", "second-value")));
        await CreateSecretAsync("cleanup-after-failure-a", "a");
        await CreateSecretAsync("cleanup-after-failure-b", "b");

        var rotationFault = new IOException("Simulated rotation outage.");
        var deleteFault = new TimeoutException("Simulated delete outage.");
        _secretHooks.OnRotate = _ => rotationFault;
        _secretHooks.OnDelete = name => name.EndsWith(":first", StringComparison.Ordinal) ? deleteFault : null;
        var failure = await Assert.ThrowsAsync<ConnectionCredentialWriteException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "new-value" },
                ["first"] = new() { ExistingSecretName = "cleanup-after-failure-a" },
                ["second"] = new() { ExistingSecretName = "cleanup-after-failure-b" }
            }
        }));

        // The rotation failure is the one reported, not the cleanup failure.
        Assert.Same(rotationFault, failure.InnerException);
        Assert.Equal([HttpConnectionSecretFields.Token], failure.FieldNames);
        // The first field's delete threw, yet the second field's replaced secret was still deleted.
        Assert.Null(await _secrets.FindAsync(Tenant, "connection:cleanup-after-failure:second"));
        Assert.NotNull(await _secrets.FindAsync(Tenant, "connection:cleanup-after-failure:first"));
        // The swallowed cleanup failure leaves a trace, and the reported rotation failure is logged at Error.
        Assert.Contains(_logger.Warnings, entry => entry.Exception == deleteFault &&
            entry.Fields.GetValueOrDefault("FieldNames") is IEnumerable<string> fields && fields.Contains("first"));
        AssertLoggedError(failure);
    }

    [Fact]
    public async Task Update_KeepsAReplacedOwnedSecretThatAConcurrentUpdateRebound()
    {
        const string connectionName = "rebound-concurrently";
        const string ownedSecretName = "connection:rebound-concurrently:token";
        await CreateConnectionAsync(connectionName, TokenValue("owned-value"));
        await CreateSecretAsync("rebound-replacement", "replacement-value");

        // After this update's save has replaced the owned secret, another update binds it again as an existing secret.
        _interceptor.AfterOuterSave = () => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = ownedSecretName }
            }
        });
        await _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { ExistingSecretName = "rebound-replacement" }
            }
        });

        Assert.NotNull(await _secrets.FindAsync(Tenant, ownedSecretName));
        Assert.Equal("owned-value", await RevealAsync(connectionName));
    }

    [Fact]
    public async Task Update_SurfacesACleanupFailureAfterASuccessfulRotation()
    {
        const string connectionName = "cleanup-after-success";
        await CreateConnectionAsync(connectionName, InlineFields((HttpConnectionSecretFields.Token, "previous-value"), ("secondary", "secondary-value")));
        await CreateSecretAsync("cleanup-after-success-replacement", "replacement");

        var deleteFault = new TimeoutException("Simulated delete outage.");
        _secretHooks.OnDelete = _ => deleteFault;
        var failure = await Assert.ThrowsAsync<ConnectionCredentialWriteException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "rotated-value" },
                ["secondary"] = new() { ExistingSecretName = "cleanup-after-success-replacement" }
            }
        }));

        Assert.Same(deleteFault, failure.InnerException);
        Assert.Equal(["secondary"], failure.FieldNames);
        Assert.Equal("rotated-value", await RevealAsync(connectionName));
        AssertLoggedError(failure);
    }

    [Fact]
    public async Task Update_ReportsAConflictWhenARotatedSecretWasDeletedAfterItsSave()
    {
        const string connectionName = "deleted-after-save";
        await CreateConnectionAsync(connectionName, TokenValue("previous-value"));

        _interceptor.AfterOuterSave = () => _secrets.DeleteAsync(Tenant, "connection:deleted-after-save:token");
        var conflict = await Assert.ThrowsAsync<ConnectionConflictException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = TokenValue("stale-value")
        }));

        Assert.Contains($"'{HttpConnectionSecretFields.Token}'", conflict.Message);

        // The deleted secret freed its name, so retrying the inline value writes a new owned secret.
        await _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest { SecretFields = TokenValue("retried-value") });
        Assert.Equal("retried-value", await RevealAsync(connectionName));
    }

    [Fact]
    public async Task Update_WrapsAnOwnedSecretCreateFailureBeforeTheSave()
    {
        const string connectionName = "create-outage";
        var created = await CreateConnectionAsync(connectionName);

        var outage = new InvalidOperationException("Simulated secret create failure.");
        _secretHooks.OnCreate = _ => outage;
        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = TokenValue("new-value")
        }));

        Assert.Same(outage, failure.InnerException);
        Assert.DoesNotContain("Simulated", failure.Message);
        Assert.Equal(created.Version, (await _manager.FindAsync(Tenant, connectionName))!.Version);
    }

    [Fact]
    public async Task A_provider_that_omits_the_revision_is_refused_before_saving_the_connection()
    {
        const string connectionName = "missing-revision";
        var created = await CreateConnectionAsync(connectionName, TokenValue("original"));
        _secretHooks.OnFind = _ => new SecretMetadata { Id = "secret", OwnerId = created.IncarnationId, TenantId = Tenant };

        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() =>
            _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest { SecretFields = TokenValue("new-value") }));

        Assert.IsType<SecretStoreConfigurationException>(failure.InnerException);
        AssertLoggedError(failure, "update", retryable: false);
        Assert.Equal(created.Version, (await _manager.FindAsync(Tenant, connectionName))!.Version);
        Assert.Equal("original", await RevealAsync(connectionName));
    }

    [Fact]
    public async Task Update_WrapsASecretStoreReadFailureBeforeTheSave()
    {
        const string connectionName = "read-outage";
        await CreateConnectionAsync(connectionName, TokenValue("previous-value"));

        _secretHooks.OnFind = _ => throw new IOException("Secret store unreachable.");
        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = TokenValue("new-value")
        }));

        Assert.IsType<IOException>(failure.InnerException);
    }

    [Fact]
    public async Task Update_ReportsAConflictWhenADeferredCreateFindsTheNameTaken()
    {
        const string connectionName = "create-taken";
        await CreateConnectionAsync(connectionName, TokenValue("previous-value"));

        // The manager reads the owned secret as absent, so it defers a create; by the time that create runs, a concurrent
        // writer has taken the name. Secrets' typed refusal classifies it: the manager never reads the secret back.
        _secretHooks.HideFind = name => name == "connection:create-taken:token";
        var conflict = await Assert.ThrowsAsync<ConnectionConflictException>(() => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = TokenValue("stale-value")
        }));

        _secretHooks.HideFind = null;
        Assert.Contains($"'{HttpConnectionSecretFields.Token}'", conflict.Message);
        Assert.Equal("previous-value", await RevealAsync(connectionName));
    }

    [Fact]
    public async Task Update_CancelledAfterItsSaveStillWritesTheNewValueAndCleansUp()
    {
        using var cancellation = new CancellationTokenSource();
        const string connectionName = "cancelled-after-save";
        await CreateConnectionAsync(connectionName, InlineFields((HttpConnectionSecretFields.Token, "previous-value"), ("secondary", "secondary-value")));
        await CreateSecretAsync("cancelled-after-save-replacement", "replacement-value");

        // The save has committed by now, so the update must finish rather than report a cancellation.
        _interceptor.AfterOuterSave = () => cancellation.CancelAsync();
        await _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest
        {
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { Value = "committed-value" },
                ["secondary"] = new() { ExistingSecretName = "cancelled-after-save-replacement" }
            }
        }, cancellation.Token);

        Assert.Equal("committed-value", await RevealAsync(connectionName));
        Assert.Null(await _secrets.FindAsync(Tenant, "connection:cancelled-after-save:secondary"));
    }

    [Fact]
    public async Task A_failed_lookup_keeps_the_cause_and_never_wraps_a_store_exception_twice()
    {
        var outage = new IOException("private-db-host");
        _interceptor.OnFind = () => outage;

        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => _manager.FindAsync(Tenant, " Sales "));

        Assert.Equal("sales", failure.ConnectionName);
        Assert.Same(outage, failure.InnerException);
        Assert.DoesNotContain(outage.Message, failure.Message);
        _interceptor.OnFind = () => failure;
        Assert.Same(failure, await Assert.ThrowsAsync<ConnectionStoreException>(() => _manager.FindAsync(Tenant, "sales")));
    }

    [Fact]
    public async Task Testing_a_connection_also_protects_the_lookup_during_resolution()
    {
        await CreateConnectionAsync("sales");
        var outage = new TimeoutException("private-db-host");
        var reads = 0;
        _interceptor.OnFind = () => ++reads == 2 ? outage : null;

        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => _operations.TestAsync(Tenant, "sales"));

        Assert.Same(outage, failure.InnerException);
    }

    [Fact]
    public async Task Testing_a_credential_reports_a_secret_store_outage_without_exposing_provider_details()
    {
        var outage = new IOException("private-db-host");

        var failure = Assert.IsType<ConnectionStoreException>(await CaptureCredentialTestFailureAsync(secretFailure: outage));

        Assert.Same(outage, failure.InnerException);
        Assert.DoesNotContain(outage.Message, failure.Message);
    }

    [Fact]
    public async Task A_connection_test_failure_passes_through_unchanged()
    {
        var outage = new IOException("connection-test-host");
        Assert.Same(outage, await CaptureCredentialTestFailureAsync(testFailure: outage));
    }

    [Fact]
    public async Task Reading_a_credential_preserves_the_authentication_challenge()
    {
        var challenge = new AuthenticationRequiredException();
        Assert.Same(challenge, await CaptureCredentialTestFailureAsync(secretFailure: challenge));
    }

    [Fact]
    public async Task Reading_a_credential_preserves_the_permission_denial()
    {
        var denial = new PermissionDeniedException();
        Assert.Same(denial, await CaptureCredentialTestFailureAsync(secretFailure: denial));
    }

    [Fact]
    public async Task Cancellation_while_reading_a_credential_passes_through()
    {
        var cancellation = new OperationCanceledException();
        Assert.Same(cancellation, await CaptureCredentialTestFailureAsync(secretFailure: cancellation));
    }

    private static async Task<Exception?> CaptureCredentialTestFailureAsync(Exception? secretFailure = null, Exception? testFailure = null)
    {
        await using var provider = ConnectionsTestComposition.CreateProvider(configure: services =>
        {
            services.RemoveAll<IConnectionTypeProvider>();
            services.AddSingleton<IConnectionTypeProvider>(new CredentialTest(testFailure));
            if (secretFailure is not null)
                services.Replace(ServiceDescriptor.Singleton<ISecretValueResolver>(new UnavailableSecrets(secretFailure)));
        });
        await using var scope = provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        await manager.CreateAsync(Tenant, BearerConnection("sales", TokenValue("owned")));
        var operations = new ConnectionOperations(scope.ServiceProvider);

        return await Record.ExceptionAsync(() => operations.TestAsync(Tenant, "sales"));
    }

    [Theory]
    [InlineData("revoke")]
    [InlineData("test")]
    public async Task A_failed_status_save_preserves_the_store_failure(string operation)
    {
        await CreateConnectionAsync("sales");
        var outage = new TimeoutException("private-db-host");
        _interceptor.BeforeOuterSave = () => Task.FromException(outage);

        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() =>
            operation == "revoke" ? _operations.RevokeAsync(Tenant, "sales") : _operations.TestAsync(Tenant, "sales"));

        Assert.Equal("sales", failure.ConnectionName);
        Assert.Same(outage, failure.InnerException);
        Assert.DoesNotContain(outage.Message, failure.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_a_connection_protects_both_stores(bool failSecretDelete)
    {
        await CreateConnectionAsync("sales", TokenValue("owned"));
        var outage = new TimeoutException("private-db-host");
        if (failSecretDelete)
            _secretHooks.OnDelete = _ => outage;
        else
            _interceptor.OnConnectionDelete = () => outage;

        var failure = await Assert.ThrowsAsync<ConnectionStoreException>(() => _manager.DeleteAsync(Tenant, "sales"));

        Assert.Equal("sales", failure.ConnectionName);
        Assert.Same(outage, failure.InnerException);
        Assert.DoesNotContain(outage.Message, failure.Message);
    }

    [Fact]
    public async Task Cancellation_while_reading_a_connection_passes_through()
    {
        var cancellation = new OperationCanceledException();
        _interceptor.OnFind = () => cancellation;

        Assert.Same(cancellation, await Assert.ThrowsAsync<OperationCanceledException>(() => _manager.FindAsync(Tenant, "sales")));
    }

    [Fact]
    public async Task Update_DoesNotOverwriteAConcurrentRevoke()
    {
        await CreateConnectionAsync("raced");

        _interceptor.BeforeOuterSave = () => _operations.RevokeAsync(Tenant, "raced");
        await Assert.ThrowsAsync<ConnectionConflictException>(() => _operations.UpdateAsync(Tenant, "raced", new UpdateConnectionRequest
        {
            DisplayName = "Hijacked"
        }));

        var current = await _manager.FindAsync(Tenant, "raced");
        Assert.Equal(ConnectionStatuses.Revoked, current!.Status);
        Assert.NotEqual("Hijacked", current.DisplayName);
    }

    [Fact]
    public async Task Test_DoesNotOverwriteAConcurrentRevoke()
    {
        await CreateConnectionAsync("raced-test");

        _interceptor.BeforeOuterSave = () => _operations.RevokeAsync(Tenant, "raced-test");
        await Assert.ThrowsAsync<ConnectionConflictException>(() => _operations.TestAsync(Tenant, "raced-test"));

        var current = await _manager.FindAsync(Tenant, "raced-test");
        Assert.Equal(ConnectionStatuses.Revoked, current!.Status);
        Assert.Null(current.LastTestedAt);
    }

    [Fact]
    public void CoreContracts_HaveNoAzureOrValenceTypes()
    {
        foreach (var type in typeof(IConnectionResolver).Assembly.GetExportedTypes())
        {
            Assert.DoesNotContain("Azure", type.FullName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Valence", type.FullName, StringComparison.OrdinalIgnoreCase);
        }
    }

    private ServiceProvider CreateInstrumentedProvider() =>
        ConnectionsTestComposition.CreateProvider(NamedCredentialConfiguration(), configure: services =>
        {
            services.AddSingleton<TimeProvider>(_clock);
            services.RemoveAll<IConnectionStore>();
            services.AddSingleton<IConnectionStore>(_ => new InterceptingConnectionStore(new InMemoryConnectionStore(), _interceptor));
            services.DecorateDefaultSecretOperations(manager =>
            {
                _secretHooks.Inner = manager;
                return _secretHooks;
            });
            services.AddLogging(logging => logging.AddProvider(new ConnectionsLoggerProvider(_logger)));
            services.AddSingleton<ISecretTypeProvider, ConfigurationOnlyTextType>();
        });

    /// <summary>A secret type that no encrypted store can hold, so the real secret manager refuses an owned secret of it.</summary>
    private sealed class ConfigurationOnlyTextType() : DelegatingSecretTypeProvider(new(
        Name, "Configuration-only text", "A type no encrypted store can hold.", "text", [SecretStoreNames.Configuration]))
    {
        public const string Name = "configuration-only-text";
    }

    private static IConfiguration NamedCredentialConfiguration() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Elsa:Credentials:payments:Kind"] = "configuration",
        ["Elsa:Credentials:payments:Token"] = "cfg-token",
        ["Elsa:Credentials:payments:TokenType"] = "Bearer",
        ["Elsa:Credentials:payments:AllowedHosts:0"] = "pay.example",
        ["Elsa:Credentials:shared:AllowedHosts:0"] = "api.example"
    }).Build();

    private static CreateConnectionRequest BearerConnection(string name, IDictionary<string, ConnectionSecretFieldInput> secretFields) => new()
    {
        Name = name,
        AuthScheme = HttpAuthSchemes.Bearer,
        Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "api.example" },
        SecretFields = secretFields
    };

    private static Dictionary<string, ConnectionSecretFieldInput> TokenValue(string value) =>
        InlineFields((HttpConnectionSecretFields.Token, value));

    private static Dictionary<string, ConnectionSecretFieldInput> InlineFields(params (string Field, string Value)[] fields) =>
        fields.ToDictionary(field => field.Field, field => new ConnectionSecretFieldInput { Value = field.Value });

    /// <summary>Without <paramref name="secretFields"/>, the token is a named credential, so the connection owns no secret.</summary>
    private Task<ConnectionMetadata> CreateConnectionAsync(string name, IDictionary<string, ConnectionSecretFieldInput>? secretFields = null) =>
        _manager.CreateAsync(Tenant, BearerConnection(name, secretFields ?? new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { SourceKind = ConnectionCredentialSourceKinds.NamedCredential, NamedCredentialName = "shared" }
        }));

    private async Task RevokeSecretAsync(string name)
    {
        var secrets = _provider.GetRequiredService<ISecretRecordStore>();
        var (secret, revision) = (await secrets.FindWithRevisionAsync(Tenant, name))!;
        secret.Revoke();
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await secrets.SaveAsync(secret, revision)).Status);
    }

    /// <summary>Checks that the store's failure was logged once at Error, naming the operation and whether a retry can help.</summary>
    private void AssertLoggedError(ConnectionStoreException failure, string operation, bool retryable = true)
    {
        Assert.NotNull(failure.ConnectionName);
        var entry = AssertSingleError(failure, failure.ConnectionName);
        Assert.Equal(operation, entry.Fields["Operation"]);
        Assert.Equal(retryable, entry.Fields["Retryable"]);
    }

    /// <summary>Checks that the store's failure was logged once at Error, naming the credential fields.</summary>
    private void AssertLoggedError(ConnectionCredentialWriteException failure) =>
        Assert.Equal(failure.FieldNames, AssertSingleError(failure, failure.ConnectionName).Fields["FieldNames"]);

    private LogEntry AssertSingleError(Exception failure, string connectionName)
    {
        var entry = Assert.Single(_logger.Entries, entry => entry.Level == LogLevel.Error);
        Assert.Same(failure.InnerException, entry.Exception);
        Assert.Equal(connectionName, entry.Fields["ConnectionName"]);
        return entry;
    }

    /// <summary>Stands in for another request that deletes the connection and saves one of its own under the name.</summary>
    private static void ReplaceConnection(IConnectionStore connectionStore, string connectionName)
    {
        // The in-memory store completes synchronously, so the secret-store hook can run these inline.
        Assert.True(connectionStore.DeleteAsync(Tenant, connectionName).GetAwaiter().GetResult());
        var replacement = new ConnectionDocument
        {
            Definition = new ConnectionDefinition
            {
                TenantId = Tenant,
                Name = connectionName,
                DisplayName = "Saved by another request",
                TypeName = ConnectionTypeNames.Http,
                AuthScheme = HttpAuthSchemes.Bearer
            }
        };
        Assert.True(connectionStore.TryAddAsync(replacement).AsTask().GetAwaiter().GetResult());
        connectionStore.SaveAsync(replacement).AsTask().GetAwaiter().GetResult();
    }

    private Task<SecretMetadata> CreateSecretAsync(string name, string value) =>
        _secrets.CreateAsync(Tenant, new CreateSecretRequest { Name = name, Value = value });

    private async Task<string> RevealAsync(string connectionName)
    {
        await using var resolved = await _resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = Tenant, Name = connectionName });
        return (await resolved.GetSensitiveAsync(HttpConnectionSecretFields.Token)).Reveal();
    }

    private Func<Task> ConcurrentDisplayNameUpdate(string connectionName) =>
        () => _operations.UpdateAsync(Tenant, connectionName, new UpdateConnectionRequest { DisplayName = "Concurrent update" });

    private Func<Task> RotateConcurrently(string secretName) =>
        () => _secrets.RotateAsync(Tenant, secretName, new RotateSecretRequest { Value = "concurrent-value" });

    /// <summary>Wraps a real secret manager and lets a test fail or hide individual calls, to script faults the real one never raises on demand.</summary>
    private sealed class ScriptedSecretOperations : ISecretOperations
    {
        public ISecretOperations Inner { get; set; } = null!;
        public Func<string, Exception?>? OnCreate { get; set; }
        public Func<CreateSecretRequest, CreateSecretRequest>? RewriteCreate { get; set; }
        public Func<string, Exception?>? OnRotate { get; set; }
        public Func<string, Exception?>? OnDelete { get; set; }
        public Func<string, bool>? HideFind { get; set; }
        public Func<string, SecretMetadata>? OnFind { get; set; }
        public List<CancellationToken> DeleteTokens { get; } = [];
        public int Rollbacks { get; private set; }

        public Task<SecretMetadata> CreateAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken = default)
        {
            if (OnCreate?.Invoke(request.Name) is { } fault)
                throw fault;
            return Inner.CreateAsync(tenantId, RewriteCreate?.Invoke(request) ?? request, cancellationToken);
        }

        public async Task<PendingSecretCreation> CreatePendingAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken = default)
        {
            if (OnCreate?.Invoke(request.Name) is { } fault)
                throw fault;
            var creation = await Inner.CreatePendingAsync(tenantId, RewriteCreate?.Invoke(request) ?? request, cancellationToken);
            return new PendingSecretCreation(() =>
            {
                Rollbacks++;
                if (OnDelete?.Invoke(request.Name) is { } failure)
                    throw failure;
                return creation.RollBackAsync();
            });
        }

        public Task<Page<SecretMetadata>> ListAsync(string tenantId, SecretQuery query, CancellationToken cancellationToken) =>
            Inner.ListAsync(tenantId, query, cancellationToken);

        public async Task<SecretMetadata?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default)
        {
            if (HideFind?.Invoke(name) == true)
                return null;
            return OnFind?.Invoke(name) ?? await Inner.FindAsync(tenantId, name, cancellationToken);
        }

        public Task<SecretMetadata> RotateAsync(string tenantId, string name, RotateSecretRequest request, CancellationToken cancellationToken = default)
        {
            if (OnRotate?.Invoke(name) is { } fault)
                throw fault;
            return Inner.RotateAsync(tenantId, name, request, cancellationToken);
        }

        public Task<SecretMetadata> UpdateAsync(string tenantId, string name, string? displayName, string? description, CancellationToken cancellationToken) =>
            Inner.UpdateAsync(tenantId, name, displayName, description, cancellationToken);

        public Task<SecretMetadata?> RevokeAsync(string tenantId, string name, CancellationToken cancellationToken) =>
            Inner.RevokeAsync(tenantId, name, cancellationToken);

        public Task<SecretTestResult> TestAsync(string tenantId, string name, CancellationToken cancellationToken) =>
            Inner.TestAsync(tenantId, name, cancellationToken);

        public Task<bool> DeleteAsync(string tenantId, string name, string? expectedOwnerId = null, CancellationToken cancellationToken = default)
        {
            DeleteTokens.Add(cancellationToken);
            if (OnDelete?.Invoke(name) is { } fault)
                throw fault;
            return Inner.DeleteAsync(tenantId, name, expectedOwnerId, cancellationToken);
        }
    }

    private sealed class CredentialTest(Exception? failure) : IConnectionTypeProvider
    {
        public ConnectionTypeDescriptor Descriptor { get; } = new HttpConnectionTypeProvider().Descriptor;

        public async Task<ConnectionTestResult> TestAsync(IResolvedConnection connection, CancellationToken cancellationToken)
        {
            if (failure is not null)
                throw failure;
            await connection.GetSensitiveAsync(HttpConnectionSecretFields.Token, cancellationToken);
            return new ConnectionTestResult { Succeeded = true };
        }
    }

    private sealed class UnavailableSecrets(Exception failure) : ISecretValueResolver
    {
        public Task<ResolvedSecret> ResolveAsync(string tenantId, SecretReference reference, CancellationToken cancellationToken) =>
            Task.FromException<ResolvedSecret>(failure);

        public Task<ResolvedSecret> ResolveOwnedAsync(string tenantId, string name, string ownerId, CancellationToken cancellationToken) =>
            Task.FromException<ResolvedSecret>(failure);
    }

    private sealed class SaveInterceptor
    {
        public Func<Exception?>? OnFind { get; set; }
        public Func<Task>? BeforeOuterSave { get; set; }
        public Func<Task>? AfterOuterSave { get; set; }
        public Func<Task>? BeforeConditionalDelete { get; set; }
        public Func<Exception?>? OnConnectionDelete { get; set; }
        public List<CancellationToken> ConnectionDeleteTokens { get; } = [];
    }

    private sealed class InterceptingConnectionStore(IConnectionStore inner, SaveInterceptor interceptor) : IConnectionStore
    {
        private int _saveDepth;

        public ValueTask<ConnectionDocument?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default) =>
            interceptor.OnFind?.Invoke() is { } fault ? throw fault : inner.FindAsync(tenantId, name, cancellationToken);

        public ValueTask<bool> IsSecretReferencedAsync(
            string tenantId,
            string secretName,
            string? excludedConnectionName = null,
            CancellationToken cancellationToken = default) =>
            inner.IsSecretReferencedAsync(tenantId, secretName, excludedConnectionName, cancellationToken);

        public ValueTask<IReadOnlyList<ConnectionDocument>> ListAsync(string tenantId, ConnectionQuery? query = null, CancellationToken cancellationToken = default) =>
            inner.ListAsync(tenantId, query, cancellationToken);

        public ValueTask<bool> TryAddAsync(ConnectionDocument document, CancellationToken cancellationToken = default) =>
            inner.TryAddAsync(document, cancellationToken);

        public async ValueTask SaveAsync(ConnectionDocument document, CancellationToken cancellationToken = default)
        {
            var isOuterSave = Interlocked.Increment(ref _saveDepth) == 1;
            try
            {
                if (isOuterSave)
                    await RunOnceAsync(interceptor.BeforeOuterSave, () => interceptor.BeforeOuterSave = null);

                await inner.SaveAsync(document, cancellationToken);

                if (isOuterSave)
                    await RunOnceAsync(interceptor.AfterOuterSave, () => interceptor.AfterOuterSave = null);
            }
            finally
            {
                Interlocked.Decrement(ref _saveDepth);
            }
        }

        private static async Task RunOnceAsync(Func<Task>? hook, Action clear)
        {
            clear();
            if (hook is not null)
                await hook();
        }

        public Task<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken = default)
        {
            interceptor.ConnectionDeleteTokens.Add(cancellationToken);
            if (interceptor.OnConnectionDelete?.Invoke() is { } fault)
                throw fault;
            return inner.DeleteAsync(tenantId, name, cancellationToken);
        }

        public async Task<bool> TryDeleteAsync(string tenantId, string name, ConnectionRevision expected, CancellationToken cancellationToken = default)
        {
            interceptor.ConnectionDeleteTokens.Add(cancellationToken);
            if (interceptor.OnConnectionDelete?.Invoke() is { } fault)
                throw fault;
            await RunOnceAsync(interceptor.BeforeConditionalDelete, () => interceptor.BeforeConditionalDelete = null);
            return await inner.TryDeleteAsync(tenantId, name, expected, cancellationToken);
        }
    }

}
