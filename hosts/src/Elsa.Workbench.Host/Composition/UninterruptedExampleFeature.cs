using CShells.Features;
using Elsa.Activities;
using Elsa.Activities.Composition;
using Elsa.Activities.Sequence.Activities;
using Elsa.Workflows.Design.Composition;

namespace Elsa.Workbench.Composition;

/// <summary>Development-only authoring example. Executes as a Sequence and provides no transaction.</summary>
[ShellFeature("UninterruptedExample", DependsOn = new object[] { "ActivityComposition", "ActivitiesSequence" })]
public sealed class UninterruptedExampleFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services) =>
        services.AddActivity<UninterruptedSequence>().AddActivityComposition(options =>
            options.Require<UninterruptedSequence, MaySuspend>(Sequence.ActivitiesSlotName, false));
}

[Activity("Workbench.UninterruptedSequence", Icon = "ListChecks")]
[ActivityStructure(Sequence.StructureKind, Sequence.StructureSchemaVersion, Mode = "sequence", SupportsScopedVariables = true)]
[ActivityChildSlot(Sequence.ActivitiesSlotName, "activities", "Activities", ActivityChildSlotCardinalities.Many)]
[Characteristic<MaySuspend>(false, "The sequence only schedules child work.")]
[Characteristic<MayStartWorkflow>(false, "Does not directly start a workflow.")]
[Characteristic<MayHaveExternalEffects>(false, "No direct external effect.")]
public sealed class UninterruptedSequence : Sequence;
