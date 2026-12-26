using Elsa.Workflows.Engine.Serving;
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Activities = Elsa.Activities;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.TestSupport;

public static partial class Compiled
{
    private static readonly ConcurrentDictionary<string, Activities.ActivityRegistration> TestContainers = new(StringComparer.Ordinal);

    /// <summary>The registration of a container that a test wrote. <see cref="Containers"/> runs it from then on.</summary>
    public static Activities.ActivityRegistration ContainerOf<TActivity>() where TActivity : Activities.CompositeActivity
    {
        var registration = RegistrationOf<TActivity>();
        return TestContainers.GetOrAdd(registration.Descriptor.Type, registration);
    }

    /// <summary>
    /// Runs the shipped containers, and those of <see cref="ContainerOf{T}"/>, as a host does.
    /// <paramref name="context"/> can stand between a container and the engine.
    /// </summary>
    public static Native.INativeHostedComposites Containers(
        Func<Native.CompositeContext, Activities.CompositeContext, Activities.CompositeContext>? context = null) =>
        new InstalledComposites(ContainerServices.Value.GetRequiredService<IServiceScopeFactory>(), context);

    private static readonly Lazy<IServiceProvider> ContainerServices = new(() =>
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<Activities.IActivityRegistry, ContainerRegistry>();
        return services.BuildServiceProvider();
    });

    private sealed class ContainerRegistry : Activities.IActivityRegistry
    {
        private readonly Activities.IActivityRegistry _installed = FixtureActivityRegistry(EngineHostCapabilities.All);

        public IReadOnlyList<Activities.ActivityRegistration> All => [.. _installed.All, .. TestContainers.Values];

        public Activities.ActivityRegistration? Find(string type, string version) =>
            TestContainers.GetValueOrDefault(type) ?? _installed.Find(type, version);
    }
}
