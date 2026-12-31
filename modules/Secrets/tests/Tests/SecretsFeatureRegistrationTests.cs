using CShells.Features;
using CShells.Lifecycle;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Contracts;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Encryption;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Scopes;
using Elsa.Secrets.Core.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretsFeatureRegistrationTests
{
    [Fact]
    public async Task A_secret_keeps_its_compact_id_with_a_different_host_generator_and_a_simulated_clock()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var services = new ServiceCollection()
            .AddSingleton<TimeProvider>(clock)
            .AddScoped<IIdentityGenerator, ApplicationIdentities>();
        Support.SecretTestIdentity.Register(services);
        services.AddSecretsCore();
        services.Configure<SecretsOptions>(options => options.EncryptionKey = "tests-only-secret-key");
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        Support.SecretTestIdentity.SignIn(scope.ServiceProvider, "tenant-a", SecretAdministration.WritePermission);
        var manager = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();

        var created = await manager.CreateAsync("tenant-a", new CreateSecretRequest { Name = "sample", Value = "synthetic" });

        Assert.Equal(DateTimeOffset.UnixEpoch, created.CreatedAt);
        Assert.Equal(Support.SecretKeyLimit.SecretIdLength, created.Id.Length);
        Assert.IsType<ApplicationIdentities>(scope.ServiceProvider.GetRequiredService<IIdentityGenerator>());
    }

    private sealed class ApplicationIdentities : IIdentityGenerator
    {
        public string Generate() => throw new InvalidOperationException("Only application entities should use this generator.");
    }

    [Fact]
    public void AddSecrets_Registers_Default_Services()
    {
        using var provider = new ServiceCollection().AddSecrets().BuildServiceProvider();

        Assert.IsType<ProtectedSecretAdministration>(provider.GetRequiredService<ISecretAdministration>());
        Assert.Null(provider.GetService<ISecretOperations>());
        Assert.IsType<DefaultSecretValueResolver>(provider.GetRequiredService<ISecretValueResolver>());
        Assert.IsType<InMemorySecretRecordStore>(provider.GetRequiredService<ISecretRecordStore>());
        Assert.Contains(provider.GetServices<ISecretStore>(), x => x is EncryptedSecretStore);
        Assert.Contains(provider.GetServices<ISecretStore>(), x => x is ConfigurationSecretStore);
        var validator = Assert.Single(provider.GetServices<SecretsStartupValidator>());
        Assert.Contains(provider.GetServices<IHostedService>(), service => ReferenceEquals(service, validator));
        Assert.Contains(provider.GetServices<IShellInitializer>(), service => ReferenceEquals(service, validator));
        var secretDescriptor = provider.GetServices<IExpressionDescriptorProvider>()
            .SelectMany(x => x.GetDescriptors())
            .Single(x => x.TypeName == "Secret");
        Assert.Equal(ExpressionEditingMode.Reference, secretDescriptor.EditingMode);
    }

    [Fact]
    public void A_custom_value_resolver_swaps_in_without_touching_the_lifecycle_facade()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISecretValueResolver, CustomValueResolver>();
        using var provider = services.AddSecrets().BuildServiceProvider();

        Assert.IsType<CustomValueResolver>(provider.GetRequiredService<ISecretValueResolver>());
        Assert.IsType<ProtectedSecretAdministration>(provider.GetRequiredService<ISecretAdministration>());
        Assert.Null(provider.GetService<ISecretOperations>());
    }

    [Fact]
    public void Scope_suggestions_follow_enabled_shell_module_composition()
    {
        using var enabled = ComposeShell(new ScopeCatalogFeature(), new SecretsFeature());
        using var disabled = ComposeShell(new SecretsFeature());

        Assert.Equal("billing", Assert.Single(enabled.GetRequiredService<SecretScopeRegistry>().List()).Name);
        Assert.Empty(disabled.GetRequiredService<SecretScopeRegistry>().List());
    }

    private sealed class CustomValueResolver : ISecretValueResolver
    {
        public Task<ResolvedSecret> ResolveAsync(string tenantId, SecretReference reference, CancellationToken cancellationToken = default)
            => Task.FromResult(ResolvedSecret.Failure(SecretResolutionFailureCode.NotFound, "custom"));
    }

    [Fact]
    public void Secrets_feature_builds_the_key_ring_from_its_settings()
    {
        using var provider = Compose(new SecretsFeature
        {
            EncryptionKey = "first-key",
            Keys = new Dictionary<string, string> { ["2026-10"] = "rotated-key" },
            ActiveKeyId = "2026-10"
        });

        var keyRing = provider.GetRequiredService<ISecretKeyRing>();
        Assert.Equal("2026-10", keyRing.ActiveKey.KeyId);
        Assert.True(keyRing.TryGetKey(SecretEncryptionKey.LegacyKeyId, out _));
    }

    [Fact]
    public void Secrets_feature_with_only_an_encryption_key_can_protect_values()
    {
        using var provider = Compose(new SecretsFeature { EncryptionKey = "only-key" });

        var protector = provider.GetRequiredService<ISecretValueProtector>();
        Assert.Equal("value", protector.Unprotect(protector.Protect("value")));
        Assert.Equal(SecretEncryptionKey.LegacyKeyId, provider.GetRequiredService<ISecretKeyRing>().ActiveKey.KeyId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void Secrets_feature_without_key_settings_keeps_the_host_configured_keys(string? unset)
    {
        // A host that configures SecretsOptions itself must not have its keys blanked by a feature whose settings are unset.
        using var provider = Compose(
            new SecretsFeature { EncryptionKey = unset, ActiveKeyId = unset },
            options =>
            {
                options.EncryptionKey = "host-first-key";
                options.Keys.Add(new SecretEncryptionKeyOptions { KeyId = "host-rotated", Key = "host-rotated-key" });
                options.ActiveKeyId = "host-rotated";
            });

        var keyRing = provider.GetRequiredService<ISecretKeyRing>();
        Assert.Equal("host-rotated", keyRing.ActiveKey.KeyId);
        Assert.True(keyRing.TryGetKey(SecretEncryptionKey.LegacyKeyId, out _));
    }

    private static ServiceProvider Compose(SecretsFeature feature, Action<SecretsOptions>? hostOptions = null)
    {
        var services = new ServiceCollection();
        if (hostOptions is not null)
            services.Configure(hostOptions);

        feature.ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    private static ServiceProvider ComposeShell(params IShellFeature[] features)
    {
        var services = new ServiceCollection();
        foreach (var feature in features)
            feature.ConfigureServices(services);

        return services.BuildServiceProvider();
    }

    private sealed class ScopeCatalogFeature : IShellFeature
    {
        public void ConfigureServices(IServiceCollection services) =>
            services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretScopeProvider, BillingScopeProvider>());
    }

    private sealed class BillingScopeProvider : ISecretScopeProvider
    {
        public IEnumerable<SecretScopeDescriptor> GetScopes() =>
        [
            new("billing", "Billing")
        ];
    }
}
