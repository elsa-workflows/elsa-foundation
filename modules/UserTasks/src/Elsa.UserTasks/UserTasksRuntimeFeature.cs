using CShells.Features;
using CShells.Lifecycle;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.UserTasks.Durability;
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
        Activities.ActivityServiceCollectionExtensions.AddActivityKeys(services, UserTaskWork.Prefix, tracksResumption: true);
        Activities.ActivityServiceCollectionExtensions.AddActivity<CreateUserTask>(services, options => options.UsesKeys(UserTaskWork.Prefix));
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivityInputSourceConstraintProvider, UserTaskInputConstraint>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IRegisteredActivityInputValidator, UserTaskInputConstraint>());
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<ModuleUserTaskRuntime>();
        services.AddSingleton<IActorUserTaskRuntime>(services => services.GetRequiredService<ModuleUserTaskRuntime>());
        Activities.JobServiceCollectionExtensions.AddJob<UserTaskCreation, OperationResult<bool>, OpenUserTaskHandler>(services, UserTaskWork.Open.Job);
        Activities.JobServiceCollectionExtensions.AddJob<UserTaskSignal, OperationResult<UserTaskResponse?>, SettleUserTaskHandler>(services, UserTaskWork.Settle.Job);
        Activities.JobServiceCollectionExtensions.AddJob<UserTaskSignal, Activities.ActivityUnit, CloseUserTaskHandler>(services, UserTaskWork.Close);
        services.AddSingleton<UserTaskRelay>();
        services.AddShellInitializer<StartUserTasks>(LifecyclePhase.Start, order: 110);
        services.AddShellTerminator<StopUserTasks>(LifecyclePhase.Start, order: 110);
    }
}

internal sealed class UserTaskRelay(ModuleUserTaskRuntime runtime)
{
    private CancellationTokenSource? _stop;
    private Task? _relay;

    internal async Task StartAsync(CancellationToken token)
    {
        await runtime.RequireJournalAsync(token);
        _stop = new CancellationTokenSource();
        _relay = runtime.RunAsync(_stop.Token);
    }

    internal async Task StopAsync(CancellationToken token)
    {
        if (_stop is null) return;
        try
        {
            await _stop.CancelAsync();
            if (_relay is not null) await _relay.WaitAsync(token);
        }
        finally
        {
            _stop.Dispose();
            _stop = null;
        }
    }
}

internal sealed class StartUserTasks(UserTaskRelay relay) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken) => relay.StartAsync(cancellationToken);
}

internal sealed class StopUserTasks(UserTaskRelay relay) : IShellTerminator
{
    public Task TerminateAsync(CancellationToken cancellationToken) => relay.StopAsync(cancellationToken);
}
