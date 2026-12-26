using System.Reflection;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Secrets;
using Elsa.Secrets.Core.Encryption;
using Elsa.Secrets.Encryption;
using Elsa.AI.Contributions;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Storage;
using Elsa.AI.Persistence.EntityFrameworkCore;
using Elsa.AI.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.AI.Persistence.EntityFrameworkCore.Stores;
using Elsa.Events;
using Elsa.AI.Sessions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Persistence.Tests;

/// <summary>#3441 T028: the feature's provider selection, its replacement of the store and audit trio, and its explicit selection.</summary>
public sealed class AssistantEntityFrameworkCoreFeatureTests
{
    [Fact]
    public void The_feature_is_an_opt_in_shell_feature_over_the_assistant_and_secrets_features()
    {
        var feature = typeof(AssistantEntityFrameworkCoreFeature).GetCustomAttribute<ShellFeatureAttribute>()!;

        Assert.Equal("AssistantEntityFrameworkCore", feature.Name);
        Assert.Equal(["Assistant", "Secrets"], feature.DependsOn.Cast<string>());
        Assert.Equal("Sqlite", new AssistantEntityFrameworkCoreFeature().Provider);
    }

    [Theory]
    [InlineData("Sqlite", typeof(AssistantSqliteDbContext))]
    [InlineData("SqlServer", typeof(AssistantSqlServerDbContext))]
    [InlineData("PostgreSql", typeof(AssistantPostgreSqlDbContext))]
    [InlineData("MySql", typeof(AssistantMySqlDbContext))]
    public void Each_provider_registers_its_own_context_behind_the_module_context(string provider, Type context)
    {
        var services = Composition();
        new AssistantEntityFrameworkCoreFeature { Provider = provider }.ConfigureServices(services);

        Assert.Contains(services, x => x.ServiceType == context);
        Assert.Single(services, x => x.ServiceType == typeof(AssistantDbContext));
        Assert.DoesNotContain(services, x => x.ServiceType != context && x.ServiceType.IsSubclassOf(typeof(AssistantDbContext)));
    }

    [Fact]
    public void An_unsupported_provider_or_lease_is_refused_at_registration()
    {
        Assert.ThrowsAny<Exception>(() => new AssistantEntityFrameworkCoreFeature { Provider = "Oracle" }.ConfigureServices(Composition()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AssistantEntityFrameworkCoreFeature { LeaseSeconds = 10 }.ConfigureServices(Composition()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AssistantEntityFrameworkCoreFeature { LeaseSeconds = 86_401 }.ConfigureServices(Composition()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_feature_replaces_the_record_store_and_the_audit_trio_together_in_either_order(bool assistantFirst)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new EventsFeature().ConfigureServices(services);
        if (assistantFirst) services.AddAssistant();
        services.AddAssistantEntityFrameworkCore(new() { ConnectionString = "Data Source=:memory:" });
        if (!assistantFirst) services.AddAssistant();
        AddSecrets(services);

        Assert.Single(services, x => x.ServiceType == typeof(IAssistantSessionRecordStore));
        Assert.Single(services, x => x.ServiceType == typeof(IAssistantAuditSink));
        Assert.Single(services, x => x.ServiceType == typeof(IAssistantAuditReader));
        Assert.Single(services, x => x.ServiceType == typeof(IAssistantAuditOwnership));
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<AssistantRegistrationValidator>().Validate();
        Assert.True(Assert.IsType<EfAssistantSessionRecordStore>(provider.GetRequiredService<IAssistantSessionRecordStore>()).SupportsFencing);
        var sink = Assert.IsType<EfAssistantAuditStore>(provider.GetRequiredService<IAssistantAuditSink>());
        Assert.Same(sink, provider.GetRequiredService<IAssistantAuditReader>());
        Assert.Same(sink, provider.GetRequiredService<IAssistantAuditOwnership>());
        using var scope = provider.CreateScope();
        // The default owner is kept and backed by the durable store, so durable recovery stays supported.
        Assert.IsType<InMemoryAssistantSessionService>(scope.ServiceProvider.GetRequiredService<IAssistantSessionService>());
        Assert.Equal(AssistantDurableRecoverySupport.Supported, scope.ServiceProvider.GetRequiredService<AssistantDurableRecovery>().Evaluate());
    }

    [Fact]
    public void A_second_selection_or_a_selection_over_an_unowned_store_throws()
    {
        var twice = Composition();
        twice.AddAssistantEntityFrameworkCore(new());
        Assert.Throws<InvalidOperationException>(() => twice.AddAssistantEntityFrameworkCore(new()));
        Assert.Throws<InvalidOperationException>(() => twice.SelectAssistantSessionRecordStore(_ => throw new InvalidOperationException()));

        var replaced = Composition();
        replaced.Replace(ServiceDescriptor.Singleton<IAssistantSessionRecordStore>(_ => throw new InvalidOperationException()));
        Assert.Throws<InvalidOperationException>(() => replaced.AddAssistantEntityFrameworkCore(new()));

        var auditReplaced = Composition();
        auditReplaced.Replace(ServiceDescriptor.Singleton<IAssistantAuditReader>(_ => throw new InvalidOperationException()));
        Assert.Throws<InvalidOperationException>(() => auditReplaced.AddAssistantStores<AssistantDbContext>());
    }

    [Fact]
    public async Task An_activated_shell_migrates_and_a_restarted_host_hydrates_the_session_and_its_audit_in_database_time()
    {
        using var database = new AssistantSqliteDatabase();
        var connection = $"Data Source={Path.Combine(Path.GetDirectoryName(database.Path)!, Guid.NewGuid().ToString("N") + ".db")};Pooling=False";
        AssistantSession session;
        await using (var first = await ActivateAsync(connection, database.Keys))
        {
            var sessions = first.GetRequiredService<IAssistantSessionService>();
            session = await sessions.CreateAsync(new("tenant-1", "actor-1", "conversation-1", "provider", "explain", "Durable", AssistantPolicy.Default,
                new Dictionary<string, string>()) { Workspace = "workspace-1" });
            await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "hello", AssistantMessageStatus.Pending, null, [], []));
            // A graceful shutdown gives back the leases this host holds, while its store can still reach the database.
            await ((IAsyncDisposable)sessions).DisposeAsync();
        }

        await using var second = await ActivateAsync(connection, database.Keys);
        var restored = second.GetRequiredService<IAssistantSessionService>();
        Assert.Equal(session.Id, (await restored.FindAsync(session.Id))!.Id);
        Assert.Equal(["hello"], (await restored.ListMessagesAsync(session.Id)).Select(x => x.Content));
        var listed = await restored.ListOwnedAsync(new("actor-1", "tenant-1", "workspace-1"));
        Assert.Equal([session.Id], listed.Page!.Items.Select(x => x.Id));
        var audit = await second.GetRequiredService<IAssistantAuditReader>().ListOwnedAsync(new("actor-1", "tenant-1", session.Id, 10));
        Assert.Contains(audit.Events, x => x.Kind == AssistantAuditEventKind.SessionCreated);
    }

    private static async Task<ServiceProvider> ActivateAsync(string connection, ISecretKeyRing keys)
    {
        var services = Composition();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(keys);
        services.AddSingleton<ISecretValueProtector, DefaultSecretValueProtector>();
        new AssistantEntityFrameworkCoreFeature { ConnectionString = connection }.ConfigureServices(services);
        var provider = services.BuildServiceProvider();
        foreach (var initializer in provider.GetServices<IShellInitializer>())
            await initializer.InitializeAsync(CancellationToken.None);
        return provider;
    }

    private static ServiceCollection Composition()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new EventsFeature().ConfigureServices(services);
        services.AddAssistant();
        return services;
    }

    private static void AddSecrets(IServiceCollection services)
    {
        services.AddSingleton<ISecretKeyRing>(new TestKeyRing());
        services.AddSingleton<ISecretValueProtector, DefaultSecretValueProtector>();
    }
}
