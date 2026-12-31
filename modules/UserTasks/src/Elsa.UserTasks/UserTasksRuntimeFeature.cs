using CShells.Features;
using CShells.Lifecycle;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Activities = Elsa.Activities;

namespace Elsa.UserTasks;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestExtension("capabilityGroupId", "elsa.user-tasks")]
[ManifestFeatureCategory("Workflows")]
[ShellFeature(name: "UserTasksRuntime", DisplayName = "User Tasks Runtime",
    Description = "Owns the registered task activity and reconciles accepted task responses.",
    DependsOn = ["WorkflowsRuntimeUserTaskArchiveEntityFrameworkCore"])]
public sealed class UserTasksRuntimeFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        Activities.ActivityServiceCollectionExtensions.AddActivityKeys(services, UserTaskKeys.Prefix, tracksResumption: true);
        Activities.ActivityServiceCollectionExtensions.AddActivity<CreateUserTask>(services, options => options.UsesKeys(UserTaskKeys.Prefix));
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivityInputSourceConstraintProvider, UserTaskInputConstraint>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IRegisteredActivityInputValidator, UserTaskInputConstraint>());
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<UserTaskJournals>();
        services.AddSingleton<UserTaskReconciler>();
        services.AddSingleton<IActorUserTaskRuntime>(services => services.GetRequiredService<UserTaskReconciler>());
        Activities.JobServiceCollectionExtensions.AddJob<UserTaskCreation, UserTaskJobResult<bool>, OpenUserTaskHandler>(services, UserTaskJobs.Open);
        Activities.JobServiceCollectionExtensions.AddJob<UserTaskSignal, UserTaskJobResult<UserTaskResponse?>, SettleUserTaskHandler>(services, UserTaskJobs.Settle);
        Activities.JobServiceCollectionExtensions.AddJob<UserTaskSignal, Activities.ActivityUnit, CloseUserTaskHandler>(services, UserTaskJobs.Close);
        services.AddSingleton<UserTaskRelay>();
        services.AddShellInitializer<StartUserTasks>(LifecyclePhase.Start, order: 110);
        services.AddShellTerminator<StopUserTasks>(LifecyclePhase.Start, order: 110);
    }
}
