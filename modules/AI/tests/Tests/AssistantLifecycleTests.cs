using CShells.Lifecycle;
using Elsa.AI.Core;
using Elsa.Events;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Elsa.AI.Tests;

/// <summary>The same startup checks and graceful stop run in a plain host and in each shell generation.</summary>
public sealed class AssistantLifecycleTests
{
    [Fact]
    public void The_shell_registration_ties_startup_and_stop_to_the_shell_once()
    {
        var services = new ServiceCollection();
        services.AddAssistant();
        services.AddAssistant();

        Assert.Single(services.Select(x => x.ImplementationInstance).OfType<ShellInitializerRegistration>(),
            x => x.InitializerType == typeof(AssistantShellLifecycle));
        var terminator = Assert.Single(services.Select(x => x.ImplementationInstance).OfType<ShellTerminatorRegistration>(),
            x => x.TerminatorType == typeof(AssistantShellLifecycle));
        Assert.Equal(LifecyclePhase.Default, terminator.Phase);
    }

    [Fact]
    public async Task A_plain_host_holds_sessions_and_releases_their_leases_when_it_stops()
    {
        await using var provider = PlainServices().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var host = Assert.Single(provider.GetServices<IHostedService>());
        await host.StartAsync(CancellationToken.None);
        var session = await CreateAsync(provider.GetRequiredService<IAssistantSessionService>());
        var store = provider.GetRequiredService<IAssistantSessionRecordStore>();
        Assert.NotNull((await store.LoadAsync(session.Id))!.LeaseExpiresAt);

        await host.StopAsync(CancellationToken.None);

        Assert.Null((await store.LoadAsync(session.Id))!.LeaseExpiresAt);
    }

    [Fact]
    public async Task A_plain_host_refuses_two_record_stores_at_startup()
    {
        var services = PlainServices();
        services.AddSingleton<IAssistantSessionRecordStore>(new InMemoryAssistantSessionRecordStore());
        await using var provider = services.BuildServiceProvider();

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetServices<IHostedService>().Single().StartAsync(CancellationToken.None));
    }

    private static ServiceCollection PlainServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new EventsFeature().ConfigureServices(services);
        services.AddAssistantCore();
        services.AddAssistantCore();
        return services;
    }

    [Fact]
    public async Task A_stopping_shell_releases_every_loaded_lease_and_the_owner_then_refuses_new_work()
    {
        await using var provider = AssistantTestServices.Create();
        var sessions = provider.GetRequiredService<IAssistantSessionService>();
        var store = provider.GetRequiredService<IAssistantSessionRecordStore>();
        var first = await CreateAsync(sessions);
        var second = await CreateAsync(sessions);
        Assert.NotNull((await store.LoadAsync(first.Id))!.LeaseExpiresAt);

        await provider.GetRequiredService<AssistantShellLifecycle>().TerminateAsync();

        Assert.Null((await store.LoadAsync(first.Id))!.LeaseExpiresAt);
        Assert.Null((await store.LoadAsync(second.Id))!.LeaseExpiresAt);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => sessions.FindAsync("not-loaded-yet"));
    }

    [Fact]
    public async Task A_replaced_session_service_owns_its_own_shutdown()
    {
        await using var provider = AssistantTestServices.Create(services =>
            services.Replace(ServiceDescriptor.Singleton<IAssistantSessionService>(new UnusedSessionService())));

        await provider.GetRequiredService<AssistantShellLifecycle>().TerminateAsync();
    }

    private static Task<AssistantSession> CreateAsync(IAssistantSessionService sessions) => sessions.CreateAsync(new("tenant-1", "actor-1",
        "conversation-1", DeterministicAssistantProvider.Id, "explain", null, AssistantPolicy.Default, new Dictionary<string, string>()));

    private sealed class UnusedSessionService : IAssistantSessionService
    {
        private static Exception Unused() => new InvalidOperationException("A replaced session service is never shut down by the default lifecycle.");
        public Task<AssistantSession> CreateAsync(AssistantSessionCreateRequest request, CancellationToken cancellationToken = default) => throw Unused();
        public Task<AssistantSession?> FindAsync(string sessionId, CancellationToken cancellationToken = default) => throw Unused();
        public Task<AssistantMessage> AddMessageAsync(string sessionId, AssistantMessageCreateRequest request, CancellationToken cancellationToken = default) => throw Unused();
        public Task<IReadOnlyCollection<AssistantMessage>> ListMessagesAsync(string sessionId, CancellationToken cancellationToken = default) => throw Unused();
        public Task<AssistantMessage?> FindMessageAsync(string sessionId, string messageId, CancellationToken cancellationToken = default) => throw Unused();
        public Task<AssistantMessage?> FindLatestMessageAsync(string sessionId, AssistantMessageRole? role = null, CancellationToken cancellationToken = default) => throw Unused();
        public Task SetMessageStatusAsync(string sessionId, string messageId, AssistantMessageStatus status, CancellationToken cancellationToken = default) => throw Unused();
        public Task AddContextAsync(string sessionId, IReadOnlyCollection<AssistantContextAttachment> attachments, CancellationToken cancellationToken = default) => throw Unused();
        public Task<IReadOnlyCollection<AssistantContextAttachment>> ListContextAsync(string sessionId, CancellationToken cancellationToken = default) => throw Unused();
    }
}
