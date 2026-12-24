using System.Reflection;
using System.Security.Cryptography;
using CShells.Configuration;
using CShells.Features;
using Elsa.Activities;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.Design.Reconciliation.Clr;
using Elsa.Activities.Flowchart;
using Elsa.Activities.Primitives;
using Elsa.Activities.Scheduling;
using Elsa.Activities.Sequence;
using Elsa.Events;
using Elsa.Expressions;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Locking.Database;
using Elsa.Locking.FileSystem;
using Elsa.Serialization.SystemText;
using Elsa.Tasks;
using Elsa.Workflows.Design.Validations;
using Elsa.Workflows.Publishing;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Scheduling;

namespace Elsa.Hosting;

/// <summary>The one shell an embedded app runs Elsa in, apart from its database features.</summary>
internal static class EmbeddedShell
{
    public const string Name = "default";

    /// <summary>
    /// Signs the page tokens that the store hands out. They live no longer than one request in this process, so no key has to be configured.
    /// </summary>
    public static string PagingKey { get; } = RandomNumberGenerator.GetHexString(64);

    /// <summary>The assemblies CShells looks for features in.</summary>
    public static Assembly[] FeatureAssemblies { get; } =
    [
        typeof(EmbeddedWorkflowsFeature).Assembly,
        typeof(ActivitiesControlFlowFeature).Assembly,
        typeof(ActivitiesFlowchartFeature).Assembly,
        typeof(ActivitiesPrimitivesFeature).Assembly,
        typeof(ActivitiesSequenceFeature).Assembly,
        typeof(ClrActivityReconciliationFeature).Assembly,
        typeof(DatabaseLockingFeature).Assembly,
        typeof(EventsFeature).Assembly,
        typeof(ExpressionsFeature).Assembly,
        typeof(FileSystemLockingFeature).Assembly,
        typeof(JintFeature).Assembly,
        typeof(JavaScriptFeature).Assembly,
        typeof(KernelActivitiesSchedulingFeature).Assembly,
        typeof(RuntimeArtifactsEntityFrameworkCoreFeature).Assembly,
        typeof(SerializationFeature).Assembly,
        typeof(TasksFeature).Assembly,
        typeof(WorkflowDesignValidationsFeature).Assembly,
        typeof(WorkflowsPublishingFeature).Assembly,
        typeof(WorkflowsRuntimeKernelFeature).Assembly,
        typeof(WorkflowsRuntimeKernelInProcessHostingFeature).Assembly,
        typeof(WorkflowsRuntimeScheduleCalculationFeature).Assembly
    ];

    public static void Configure(ShellBuilder shell, EmbeddedWorkflows workflows) => shell
        .WithFeature<RuntimePublicationEntityFrameworkCoreFeature>()
        .WithFeature<SerializationFeature>()
        .WithFeature<ExpressionsFeature>()
        .WithFeature<JintFeature>()
        .WithFeature<JavaScriptFeature>()
        .WithFeature<ActivitiesPrimitivesFeature>()
        .WithFeature<ActivitiesSequenceFeature>()
        .WithFeature<ActivitiesControlFlowFeature>()
        .WithFeature<ActivitiesFlowchartFeature>()
        .WithFeature<KernelActivitiesSchedulingFeature>()
        .WithFeature<EmbeddedWorkflowsFeature>(feature => feature.Workflows = workflows);
}
