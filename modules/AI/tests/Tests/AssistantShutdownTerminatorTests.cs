using CShells.Lifecycle;
using Elsa.Events;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Storage;
using Elsa.AI.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Tests;

/// <summary>
/// #3441 story 2.1: the default feature registers one shell terminator that gives the owner's leases back while the
/// shell's container is still usable; disposing the container afterwards finds the work done.
/// </summary>
public sealed class AssistantShutdownTerminatorTests
{
    [Fact]
    public void The_default_composition_registers_the_lease_release_terminator_once()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new EventsFeature().ConfigureServices(services);
        services.AddAssistant();
        services.AddAssistant();

        Assert.Single(services, x => x.ServiceType == typeof(ReleaseAssistantSessionLeasesTerminator));
        var registration = Assert.Single(services.Select(x => x.ImplementationInstance).OfType<ShellTerminatorRegistration>(),
            x => x.TerminatorType == typeof(ReleaseAssistantSessionLeasesTerminator));
        Assert.Equal(LifecyclePhase.Default, registration.Phase);
    }

    [Fact]
    public async Task The_terminator_releases_every_loaded_lease_and_the_owner_then_refuses_new_work()
    {
        await using var provider = AssistantTestServices.Create();
        var sessions = provider.GetRequiredService<IAssistantSessionService>();
        var store = provider.GetRequiredService<IAssistantSessionRecordStore>();
        var first = await CreateAsync(sessions);
        var second = await CreateAsync(sessions);
        Assert.NotNull((await store.LoadAsync(first.Id))!.LeaseExpiresAt);

        await provider.GetRequiredService<ReleaseAssistantSessionLeasesTerminator>().TerminateAsync();

        Assert.Null((await store.LoadAsync(first.Id))!.LeaseExpiresAt);
        Assert.Null((await store.LoadAsync(second.Id))!.LeaseExpiresAt);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => sessions.FindAsync("not-loaded-yet"));
    }

    [Fact]
    public async Task A_replaced_session_service_owns_its_own_shutdown()
    {
        await using var provider = AssistantTestServices.Create(services =>
            services.Replace(ServiceDescriptor.Singleton<IAssistantSessionService>(new UnusedSessionService())));

        await provider.GetRequiredService<ReleaseAssistantSessionLeasesTerminator>().TerminateAsync();
    }

    private static Task<AssistantSession> CreateAsync(IAssistantSessionService sessions) => sessions.CreateAsync(new("tenant-1", "actor-1",
        "conversation-1", DeterministicAssistantProvider.Id, "explain", null, AssistantPolicy.Default, new Dictionary<string, string>()));

    private sealed class UnusedSessionService : IAssistantSessionService
    {
        private static Exception Unused() => new InvalidOperationException("A replaced session service is never shut down by the default terminator.");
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
