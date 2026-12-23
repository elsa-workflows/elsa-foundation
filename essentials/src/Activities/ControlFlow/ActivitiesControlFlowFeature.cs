extern alias ActivityContracts;

using System.Text.Json;
using ChildActivation = ActivityContracts::Elsa.Activities.ChildActivation;
using CShells.Features;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.ControlFlow.Loops;
using Elsa.Activities.If.Internal;
using Elsa.Activities.Parallel.Internal;
using Elsa.Activities.Switch.Internal;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using SwitchActivity = Elsa.Activities.Switch.Activities.Switch;

namespace Elsa.Activities.ControlFlow;

/// <summary>
/// Bundles the control-flow composite activities (If, Switch, ForEach, For, While, Do, Parallel) and
/// registers their design-side structure handlers. The activity type identities live in their original
/// per-activity namespaces (e.g. <c>Elsa.Activities.If.Activities.If</c>); only the project/folder and the
/// shell feature are consolidated here.
/// </summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Composition")]
[ShellFeature(
    name: "ActivitiesControlFlow",
    DisplayName = "Activities Control Flow",
    Description = "Control-flow composite activities (If, Switch, ForEach, For, While, Do, Parallel) and their child slot contracts."
)]
public class ActivitiesControlFlowFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Elsa.Activities.If.Activities.If)));
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Elsa.Activities.Switch.Activities.Switch)));
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Elsa.Activities.For.Activities.For)));
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Elsa.Activities.ForEach.Activities.ForEach)));
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Elsa.Activities.While.Activities.While)));
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Elsa.Activities.Do.Activities.Do)));
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Elsa.Activities.Parallel.Activities.Parallel)));

        services.AddKeyedSingleton<Func<int, JsonElement, ChildActivation, long?>>(
            typeof(Elsa.Activities.For.Activities.For), Elsa.Activities.For.Activities.For.RecoveryPosition);
        services.AddKeyedSingleton<Func<int, JsonElement, ChildActivation, long?>>(
            typeof(Elsa.Activities.ForEach.Activities.ForEach), Elsa.Activities.ForEach.Activities.ForEach.RecoveryPosition);
        services.AddKeyedSingleton<Func<int, JsonElement, ChildActivation, long?>>(
            typeof(Elsa.Activities.While.Activities.While), Loops.RegisteredLoop.RecoveryPosition);
        services.AddKeyedSingleton<Func<int, JsonElement, ChildActivation, long?>>(
            typeof(Elsa.Activities.Do.Activities.Do), Loops.RegisteredLoop.RecoveryPosition);

        services.AddSingleton<IActivityStructureHandler, IfStructureHandler>();
        services.AddSingleton<IActivityStructureHandler>(new SwitchStructureHandler());
        services.AddSingleton<IActivityStructureHandler>(new SwitchStructureHandler(SwitchActivity.LegacyStructureSchemaVersion));
        services.AddSingleton<IRuntimeStructureInputMaterializationPolicy, SwitchStructureInputPolicy>();
        services.AddSingleton<IActivityStructureHandler>(new LoopStructureHandler(LoopKind.ForEach));
        services.AddSingleton<IActivityStructureHandler>(new LoopStructureHandler(LoopKind.For));
        services.AddSingleton<IActivityStructureHandler>(new LoopStructureHandler(LoopKind.While));
        services.AddSingleton<IActivityStructureHandler>(new LoopStructureHandler(LoopKind.Do));
        services.AddSingleton<IActivityStructureHandler, ParallelStructureHandler>();

        // Activity-owned Draft validator: surfaces duplicate Switch case match values as a
        // design-time validation error. Does not block saving; the promotion gate blocks publish.
        services.AddScoped<IDraftValidator, SwitchDuplicateCaseValidator>();
    }
}
