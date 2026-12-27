using CShells.Features;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.Core.Contracts;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Elsa.Workflows.Runtime.UserTasks;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

/// <summary>Uses the shared runtime database for task journal reads and reusable task forms.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestExtension("capabilityGroupId", "elsa.user-tasks")]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Persistence")]
[ShellFeature(
    name: "WorkflowsRuntimeUserTaskArchiveEntityFrameworkCore",
    DisplayName = "User Task Journal and Forms EF Core Persistence",
    Description = "Reads the durable user task journal and stores reusable form drafts and versions.",
    DependsOn = new object[] { "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence" })]
[UsesEfModule("Workflows.Runtime")]
public sealed class RuntimeUserTaskArchiveEntityFrameworkCoreFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IUserTaskStore) && !descriptor.IsKeyedService))
            throw new InvalidOperationException("The user task journal and forms require a single persistence owner.");
        services.AddOptions<UserTaskOptions>();
        services.TryAddSingleton<UserTaskCursorCodec>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IUserTaskFormProvider, BasicUserTaskForms>());
        services.AddScoped<IUserTaskOperations>(provider => new UserTaskOperations(
            provider.GetRequiredService<IUserTaskStore>(),
            provider.GetRequiredService<IUserTaskAccess>(),
            provider.GetServices<IUserTaskFormProvider>(),
            provider.GetRequiredService<TimeProvider>(),
            null,
            provider.GetRequiredService<UserTaskCursorCodec>(),
            provider.GetRequiredService<IPersistenceAccessContextAccessor>(),
            actorRuntime: provider.GetService<IActorUserTaskRuntime>()));
        services.AddScoped<IUserTaskStore>(provider =>
        {
            var context = provider.GetRequiredService<RuntimeDbContext>();
            var access = provider.GetRequiredService<IPersistenceAccessContextAccessor>();
            return provider.GetServices<IActorUserTaskRuntime>().SingleOrDefault() is null
                ? new EfUserTaskArchiveStore(context, access)
                : new EfActorUserTaskJournal(context, access);
        });
    }
}
