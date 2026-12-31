using Elsa.Persistence.Core.Extensions;
using Elsa.Serialization.Core;
using Elsa.Workflows.Dashboard.Core;
using Elsa.Workflows.Dashboard.Core.Portfolio;
using Elsa.Workflows.Dashboard.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Dashboard.Persistence.EntityFrameworkCore.Tests;

public sealed class WorkflowPortfolioRegistrationTests
{
    [Fact]
    public void The_portfolio_requires_the_design_backend()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddWorkflowPortfolioEntityFrameworkCore());
    }

    [Fact]
    public void The_portfolio_refuses_a_mixed_runtime_backend()
    {
        var services = new ServiceCollection();
        WorkflowPublicationDefaults.Add(services);
        services.AddPersistenceCore("tenant-a");
        services.AddWorkflowsDesignEntityFrameworkCore(new() { ConnectionString = "Data Source=:memory:" });

        Assert.Throws<InvalidOperationException>(() => services.AddWorkflowPortfolioEntityFrameworkCore());
    }

    [Fact]
    public void A_replaced_design_context_leaves_the_host_registrations_untouched()
    {
        var services = WithOwnedContexts();
        var ownedContext = services.Single(descriptor => descriptor.ServiceType == typeof(WorkflowsDesignDbContext));
        services.Remove(ownedContext);
        services.AddScoped<WorkflowsDesignDbContext>(_ => throw new NotSupportedException("Foreign Design context."));

        AssertRefusedWithoutMutation(services);
    }

    [Fact]
    public void The_EF_reader_replaces_the_unavailable_default_and_is_shared_within_its_scope()
    {
        var services = WithOwnedContexts();
        services.AddWorkflowDashboard();
        using (var original = services.BuildServiceProvider())
        using (var scope = original.CreateScope())
            Assert.False(scope.ServiceProvider.GetRequiredService<IWorkflowPortfolioDataSource>().IsAvailable);

        services.AddWorkflowPortfolioEntityFrameworkCore();

        using var provider = services.BuildServiceProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var reader = Assert.Single(first.ServiceProvider.GetServices<IWorkflowPortfolioDataSource>());
        Assert.IsType<EfWorkflowPortfolioDataSource>(reader);
        Assert.Same(reader, first.ServiceProvider.GetRequiredService<IWorkflowPortfolioDataSource>());
        Assert.NotSame(reader, second.ServiceProvider.GetRequiredService<IWorkflowPortfolioDataSource>());
    }

    [Fact]
    public void Repeating_the_EF_selection_keeps_the_same_registrations_and_preserves_keyed_readers()
    {
        var services = WithOwnedContexts();
        var keyed = ServiceDescriptor.KeyedScoped<IWorkflowPortfolioDataSource>("audit", (_, _) => throw new NotSupportedException());
        services.Add(keyed);
        services.AddWorkflowPortfolioEntityFrameworkCore();
        var selected = services.ToArray();

        services.AddWorkflowPortfolioEntityFrameworkCore();

        Assert.Contains(keyed, services);
        Assert.Equal(selected, services);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_explicit_reader_prevents_EF_selection_even_when_a_fallback_is_present(bool includeFallback)
    {
        var services = WithOwnedContexts();
        if (includeFallback)
            services.AddWorkflowDashboard();
        services.AddScoped<IWorkflowPortfolioDataSource>(_ => throw new NotSupportedException("Do not instantiate readers during registration."));

        AssertRefusedWithoutMutation(services);
    }

    private static void AssertRefusedWithoutMutation(IServiceCollection services)
    {
        var original = services.ToArray();
        Assert.Throws<InvalidOperationException>(() => services.AddWorkflowPortfolioEntityFrameworkCore());
        Assert.Equal(original, services);
    }

    private static IServiceCollection WithOwnedContexts()
    {
        var services = new ServiceCollection();
        services.AddPersistenceCore("tenant-a");
        services.AddSingleton<IPayloadSerializer>(new TestPayloadSerializer());
        services.AddWorkflowsDesignEntityFrameworkCore(new() { ConnectionString = "Data Source=:memory:" });
        services.AddRuntimeArtifactsEntityFrameworkCore(new() { ConnectionString = "Data Source=:memory:" });
        return services;
    }
}
