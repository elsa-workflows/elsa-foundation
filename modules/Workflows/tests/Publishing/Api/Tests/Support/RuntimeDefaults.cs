using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Publishing.Testing;

/// <summary>Gives a test the runtime's own service for a contract, built on the stores of the test.</summary>
internal static class RuntimeDefaults
{
    public static IWorkflowTriggerIndexer TriggerIndexer(IWorkflowTriggerBindingExtractor extractor, IWorkflowTriggerBindingStore bindings) =>
        Resolve<IWorkflowTriggerIndexer>(services => services.AddSingleton(extractor).AddSingleton(bindings));

    public static IWorkflowExecutableRootWriteLeaseManager RootWriteLeases(IWorkflowExecutableStore executables, TimeProvider? time = null) =>
        Resolve<IWorkflowExecutableRootWriteLeaseManager>(services => services.AddSingleton(executables).AddSingleton(time ?? TimeProvider.System));

    public static T Resolve<T>(Action<IServiceCollection> configure) where T : notnull
    {
        var services = new ServiceCollection();
        services.AddLogging();
        configure(services);
        WorkflowPublicationDefaults.Add(services);
        return services.BuildServiceProvider().CreateScope().ServiceProvider.GetRequiredService<T>();
    }
}
