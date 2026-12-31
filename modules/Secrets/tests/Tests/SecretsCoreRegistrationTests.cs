using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretsCoreRegistrationTests
{
    [Fact]
    public async Task Repeated_core_registration_keeps_one_store_per_host_and_one_resolver_per_scope()
    {
        var services = new ServiceCollection().AddSecretsCore().AddSecretsCore();
        await using var host = Build(services);
        await using var independentHost = Build(services);
        await using var first = host.CreateAsyncScope();
        await using var second = host.CreateAsyncScope();

        Assert.Equal(2, host.GetServices<ISecretStore>().Count());
        var records = host.GetRequiredService<ISecretRecordStore>();
        Assert.Same(records, second.ServiceProvider.GetRequiredService<ISecretRecordStore>());
        Assert.NotSame(records, independentHost.GetRequiredService<ISecretRecordStore>());
        var resolver = Assert.Single(first.ServiceProvider.GetServices<ISecretValueResolver>());
        Assert.Same(resolver, first.ServiceProvider.GetRequiredService<ISecretValueResolver>());
        Assert.NotSame(resolver, second.ServiceProvider.GetRequiredService<ISecretValueResolver>());
        Assert.NotSame(first.ServiceProvider.GetRequiredService<ISecretNameValidator>(), second.ServiceProvider.GetRequiredService<ISecretNameValidator>());
        Assert.Null(first.ServiceProvider.GetService<ISecretOperations>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_resolver_selection_survives_feature_registration_in_either_order(bool selectFirst)
    {
        var services = new ServiceCollection();
        if (selectFirst)
            services.UseSecretValueResolver<HostResolver>();

        new SecretsFeature().ConfigureServices(services);
        if (!selectFirst)
            services.UseSecretValueResolver<HostResolver>();

        Assert.Throws<InvalidOperationException>(() => services.UseSecretValueResolver<DefaultSecretValueResolver>());
        await using var host = Build(services);
        await using var scope = host.CreateAsyncScope();
        Assert.IsType<HostResolver>(Assert.Single(scope.ServiceProvider.GetServices<ISecretValueResolver>()));
    }

    [Fact]
    public async Task A_keyed_resolver_stays_separate_from_the_explicit_default()
    {
        var services = new ServiceCollection();
        var keyed = new HostResolver();
        services.AddKeyedSingleton<ISecretValueResolver>("integration", keyed);
        services.AddSecretsCore().UseSecretValueResolver<HostResolver>();

        await using var host = Build(services);
        await using var scope = host.CreateAsyncScope();
        Assert.Same(keyed, scope.ServiceProvider.GetRequiredKeyedService<ISecretValueResolver>("integration"));
        Assert.NotSame(keyed, Assert.Single(scope.ServiceProvider.GetServices<ISecretValueResolver>()));
    }

    [Fact]
    public void Explicit_options_override_application_defaults_even_if_registered_first()
    {
        var services = new ServiceCollection();
        services.Configure<SecretsOptions>(options => options.DefaultWritableStoreName = "code");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Elsa:Secrets:DefaultWritableStoreName"] = "application",
            ["Elsa:Secrets:EncryptionKey"] = "configured"
        }).Build();

        services.AddSecretsCore(configuration).AddSecretsCore(configuration);
        Assert.Throws<InvalidOperationException>(() => services.AddSecretsCore(new ConfigurationBuilder().Build()));
        using var host = Build(services);
        Assert.Equal("configured", host.GetRequiredService<IOptions<SecretsOptions>>().Value.EncryptionKey);
        Assert.Equal("code", host.GetRequiredService<IOptions<WritableSecretStoreOptions>>().Value.DefaultWritableStoreName);
    }

    [Fact]
    public void Explicit_shell_settings_apply_after_host_options_even_if_the_feature_was_registered_first()
    {
        var services = new ServiceCollection();
        new SecretsFeature { DefaultWritableStoreName = "shell" }.ConfigureServices(services);
        services.Configure<SecretsOptions>(options => options.DefaultWritableStoreName = "code");

        using var host = Build(services);
        Assert.Equal("shell", host.GetRequiredService<IOptions<WritableSecretStoreOptions>>().Value.DefaultWritableStoreName);
    }

    [Fact]
    public async Task A_background_read_without_a_caller_keeps_the_actor_empty()
    {
        var sink = new RecordingSink();
        await using var host = Build(new ServiceCollection().AddSingleton<ISecretAuditSink>(sink).AddSecretsCore());
        await using var scope = host.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ISecretValueResolver>()
            .ResolveAsync("tenant", new SecretReference("absent"));

        Assert.Equal(SecretResolutionFailureCode.NotFound, result.FailureCode);
        Assert.Null(Assert.Single(sink.Records).ActorId);
    }

    [Fact]
    public async Task A_missing_name_policy_cannot_be_mistaken_for_unrestricted_access()
    {
        var services = new ServiceCollection().AddSecretsCore();
        services.AddScoped<IPermissionResourceHandler, RestrictedSecretName>();
        await using var host = Build(services);
        await using var scope = host.CreateAsyncScope();

        var inventory = scope.ServiceProvider.GetRequiredService<SecretInventoryScope>();
        await Assert.ThrowsAsync<SecretInventoryUnavailableException>(() => inventory.GetFilterAsync("tenant"));
    }

    [Fact]
    public async Task Competing_actor_sources_are_rejected_before_an_operation_is_audited()
    {
        var services = new ServiceCollection().AddSecretsCore();
        services.AddScoped<ISecretCaller>(_ => new HostCaller("one"));
        services.AddScoped<ISecretCaller>(_ => new HostCaller("two"));
        await using var host = Build(services);
        await using var scope = host.CreateAsyncScope();

        var error = Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<ISecretValueResolver>());
        Assert.Contains(nameof(ISecretCaller), error.Message);
    }

    [Fact]
    public async Task Adding_a_second_caller_after_the_HTTP_default_fails_at_startup()
    {
        var services = new ServiceCollection().AddSecrets();
        services.AddScoped<ISecretCaller>(_ => new HostCaller("custom"));
        await using var host = Build(services);
        var validator = host.GetRequiredService<SecretsStartupValidator>();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => validator.StartAsync(CancellationToken.None));

        Assert.Contains(nameof(ISecretCaller), error.Message);
    }

    [Fact]
    public async Task Registering_the_host_caller_first_keeps_it_as_the_only_actor_source()
    {
        var services = new ServiceCollection();
        services.AddScoped<ISecretCaller>(_ => new HostCaller("custom"));
        services.AddSecrets();
        await using var host = Build(services);

        await host.GetRequiredService<SecretsStartupValidator>().InitializeAsync();

        await using var scope = host.CreateAsyncScope();
        var caller = Assert.Single(scope.ServiceProvider.GetServices<ISecretCaller>());
        Assert.Equal("custom", caller.ActorId);
    }

    private sealed class HostCaller(string actorId) : ISecretCaller
    {
        public string ActorId => actorId;
    }

    [Fact]
    public async Task A_name_only_resolver_refuses_managed_credentials_by_default()
    {
        ISecretValueResolver resolver = new HostResolver();

        var result = await resolver.ResolveOwnedAsync("tenant", "field", "original-owner");

        Assert.False(result.Succeeded);
        Assert.Equal(SecretResolutionFailureCode.NotFound, result.FailureCode);
    }

    private static ServiceProvider Build(IServiceCollection services) =>
        services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

    private sealed class RecordingSink : ISecretAuditSink
    {
        public List<SecretOperationAuditRecord> Records { get; } = [];

        public ValueTask RecordAsync(SecretOperationAuditRecord record, CancellationToken cancellationToken = default)
        {
            Records.Add(record);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class HostResolver : ISecretValueResolver
    {
        public Task<ResolvedSecret> ResolveAsync(string tenantId, SecretReference reference, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
