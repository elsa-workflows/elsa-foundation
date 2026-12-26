using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Services.Values;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>What the in-process engine host registers for the installed activities it runs.</summary>
public sealed class EngineInProcessHostingRegistrationTests
{
    // #6396: a connector activity's connection applicator registers the credentials it reveals with the mask, and the host
    // masks fault text with it; one per scope, so it holds only the values of the run whose scope it belongs to.
    [Fact]
    public void The_host_registers_a_scoped_secret_mask()
    {
        var directory = Directory.CreateTempSubdirectory("engine-registration-");
        try
        {
            var services = new ServiceCollection();
            new WorkflowsEngineHostingFeature { SqlitePath = Path.Join(directory.FullName, "engine.db") }.ConfigureServices(services);

            var mask = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IRuntimeSecretMask));
            Assert.Equal(ServiceLifetime.Scoped, mask.Lifetime);
            Assert.Equal(typeof(DefaultRuntimeSecretMask), mask.ImplementationType);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_secret_mask_the_host_composes_first_is_kept()
    {
        var directory = Directory.CreateTempSubdirectory("engine-registration-");
        try
        {
            var services = new ServiceCollection().AddScoped<IRuntimeSecretMask, OwnMask>();
            new WorkflowsEngineHostingFeature { SqlitePath = Path.Join(directory.FullName, "engine.db") }.ConfigureServices(services);

            Assert.Equal(typeof(OwnMask), Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IRuntimeSecretMask)).ImplementationType);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_second_secret_mask_fails_startup_naming_both()
    {
        var directory = Directory.CreateTempSubdirectory("engine-registration-");
        try
        {
            var feature = new WorkflowsEngineHostingFeature { SqlitePath = Path.Join(directory.FullName, "engine.db") };
            var services = new ServiceCollection();
            feature.ConfigureServices(services);
            services.AddScoped<IRuntimeSecretMask, OwnMask>();

            var refused = Assert.Throws<MultipleRuntimeSecretMasksException>(() => feature.PostConfigureServices(services));

            Assert.Equal([$"'{typeof(DefaultRuntimeSecretMask).FullName}'", $"'{typeof(OwnMask).FullName}'"], refused.Implementations);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_second_job_dispatcher_fails_startup_naming_both()
    {
        var directory = Directory.CreateTempSubdirectory("engine-registration-");
        try
        {
            var feature = new WorkflowsEngineHostingFeature { SqlitePath = Path.Join(directory.FullName, "engine.db") };
            var services = new ServiceCollection().AddSingleton<IJobDispatcher, FirstScheduler>();
            feature.ConfigureServices(services);
            feature.PostConfigureServices(services);
            services.AddSingleton<IJobDispatcher, SecondScheduler>();

            var refused = Assert.Throws<InvalidOperationException>(() => feature.PostConfigureServices(services));

            Assert.Contains(nameof(FirstScheduler), refused.Message);
            Assert.Contains(nameof(SecondScheduler), refused.Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void One_secret_mask_passes_startup()
    {
        var directory = Directory.CreateTempSubdirectory("engine-registration-");
        try
        {
            var feature = new WorkflowsEngineHostingFeature { SqlitePath = Path.Join(directory.FullName, "engine.db") };
            var services = new ServiceCollection();
            feature.ConfigureServices(services);

            feature.PostConfigureServices(services);

            Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IRuntimeSecretMask));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class OwnMask : IRuntimeSecretMask
    {
        public void Register(string activityExecutionId, string referenceName, string value) { }
        public bool HasRegistrations(string activityExecutionId) => false;
        public string Mask(string activityExecutionId, string text) => text;
        public void Release(string activityExecutionId) { }
    }

    private class FirstScheduler : IJobDispatcher
    {
        public ValueTask DispatchAsync(JobDelivery delivery, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class SecondScheduler : FirstScheduler;
}
