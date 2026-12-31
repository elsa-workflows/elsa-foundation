using CShells.Lifecycle;
using Elsa.Api.Capabilities.Models;
using Elsa.Studio.Dashboard.Core;
using Elsa.Studio.Dashboard.Core.Authoring;
using Elsa.Studio.Dashboard.Core.Resources;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.AI.Dashboard.Tests;

public sealed class DashboardAuthoringRegistrationTests
{
    [Fact]
    public async Task Plain_DI_prepares_a_question_and_rechecks_access_without_advertising_an_HTTP_API()
    {
        await using var host = new DashboardAssistantHost(useShell: false);
        var draft = DashboardAssistantHost.Draft(DashboardAssistantHost.Question());

        Assert.Single((await host.Authoring.PrepareAsync(draft)).Datasets);
        Assert.DoesNotContain(host.Services.GetServices<ApiCapabilityDeclaration>(),
            declaration => declaration.CapabilityId == "elsa.api.studio-dashboard-authoring");

        host.Actors.Actor = host.Actors.Actor with { Permissions = new HashSet<string>() };
        var error = await Assert.ThrowsAsync<DashboardResourceException>(() => host.Authoring.PrepareAsync(draft).AsTask());
        Assert.Equal("denied", error.Code);
        Assert.Empty(host.Model.Seen);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_host_can_select_one_scoped_author_before_or_after_the_default(bool hostFirst)
    {
        var services = new ServiceCollection();
        if (!hostFirst)
            services.AddDashboardAuthoring();

        services.UseDashboardAuthoringService<HostAuthoringService>();
        services.AddDashboardAuthoring();
        var original = services.ToArray();
        Assert.Throws<InvalidOperationException>(() => services.UseDashboardAuthoringService<HostAuthoringService>());
        Assert.Equal(original, services);

        using var provider = services.BuildServiceProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var service = Assert.Single(first.ServiceProvider.GetServices<IDashboardAuthoringService>());
        Assert.IsType<HostAuthoringService>(service);
        Assert.Same(service, first.ServiceProvider.GetRequiredService<IDashboardAuthoringService>());
        Assert.NotSame(service, second.ServiceProvider.GetRequiredService<IDashboardAuthoringService>());
    }

    [Fact]
    public void Selecting_an_author_rejects_two_copied_defaults_without_changing_the_collection()
    {
        var parent = new ServiceCollection().AddDashboardAuthoring();
        var child = new ServiceCollection().AddDashboardAuthoring();
        foreach (var descriptor in parent)
            child.Add(descriptor);

        var original = child.ToArray();
        Assert.Throws<InvalidOperationException>(() => child.UseDashboardAuthoringService<HostAuthoringService>());
        Assert.Equal(original, child);
    }

    [Fact]
    public async Task A_shell_validates_its_own_registrations_once_after_copying_the_parent()
    {
        var parent = new ServiceCollection();
        parent.AddDashboardManagement();
        parent.AddSingleton<IDashboardActorContext>(new FixtureActor());
        var feature = new DashboardAssistantFeature();
        feature.ConfigureServices(parent);

        IServiceCollection child = new ServiceCollection();
        foreach (var descriptor in parent)
            child.Add(descriptor);
        feature.ConfigureServices(child);
        feature.ConfigureServices(child);
        child.AddSingleton<IDashboardActorContext>(new FixtureActor());

        var check = Assert.Single(child.Where(descriptor => descriptor.ServiceType == typeof(IShellInitializer))
            .Select(descriptor => descriptor.ImplementationInstance).OfType<DashboardAssistantRegistrationCheck>());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => check.InitializeAsync(CancellationToken.None));
        Assert.Contains(nameof(IDashboardActorContext), error.Message, StringComparison.Ordinal);
        parent.ValidateDashboardAuthoring();
    }

    private sealed class HostAuthoringService : IDashboardAuthoringService
    {
        public ValueTask<DashboardAuthoringContext> PrepareAsync(DashboardAuthoringDraft draft, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<DashboardAuthoringEvent> AuthorAsync(DashboardAuthoringRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
