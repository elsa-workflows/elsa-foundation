using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Mapping.ActivityMap.Rewrites;
using Elsa3.Models;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.Conversion;

internal sealed partial class Elsa3ActivityNormalizer
{
    /// <summary>The assembly of Elsa 3's built-in incident strategies and of its <c>AllowAlwaysStrategy</c>.</summary>
    private const string Elsa3CoreAssembly = "Elsa.Workflows.Core";

    /// <summary>The guidance of an incident strategy that is not an Elsa 3 built-in.</summary>
    internal const string IncidentStrategyGuidance =
        "Elsa 4 converts the two built-in strategies only: FaultStrategy becomes Fault and ContinueWithIncidentsStrategy " +
        "becomes ContinueWithIncidents. In Elsa 3, set the workflow's incident strategy to the built-in that behaves as " +
        "your custom strategy should, or clear it so the workflow takes the Elsa 4 host's default, and export again. To " +
        "keep custom incident handling, write it as an Elsa 4 incident strategy and select it on the converted workflow.";

    /// <summary>The guidance of an activation strategy other than Elsa 3's Always.</summary>
    internal const string ActivationStrategyGuidance =
        "Elsa 4 starts a new run for every start request, as Elsa 3's Always strategy did. It has no per-workflow " +
        "Singleton, Correlated singleton, Correlation or custom strategy, so the converted workflow could run more than " +
        "once at the same time; a host can only replace its start policy for every workflow it runs. In Elsa 3, set the " +
        "workflow's activation strategy to Always and export again, once the workflow is safe to run more than once at " +
        "the same time, or once whatever starts it checks for a run that is already going.";

    /// <summary>The guidance of a commit strategy.</summary>
    internal const string CommitStrategyGuidance =
        "Elsa 3 also saved the workflow's state at the points the commit strategy named. Elsa 4 has no commit " +
        "strategies: the workflow's persistence mode decides when a run's state is saved. The Durable mode saves after " +
        "every activity, as Elsa 3's ActivityExecuted strategy did. To keep that, set the converted workflow's " +
        "persistence mode to Durable; otherwise the Elsa 4 host's default mode applies.";

    /// <summary>The guidance of a reusable workflow whose consuming workflows Elsa 3 updated on publish.</summary>
    internal const string ConsumersPinnedGuidance =
        "Elsa 3 moved the workflows that use this one to its newest version whenever this one was published. In Elsa 4 " +
        "a published workflow keeps the activity version it was published with. To take a newer version of this " +
        "activity, change each workflow that uses it to that version and publish it again.";

    /// <summary>
    /// The workflow options: every member of Elsa 3.6.3's <c>WorkflowOptions</c> converts or is reported, and none is
    /// dropped silently (#6068). <c>usableAsActivity</c> decides how the import treats the workflow, and
    /// <c>activityCategory</c> becomes the imported activity's category (<c>Elsa3ReusableActivityImportMaterializer</c>);
    /// the rest are read here. Elsa 3 ignored a reusable workflow's incident, activation and commit strategies when it ran
    /// as an activity, where the calling workflow's strategies applied, so the activity has nothing to carry them to and
    /// they are not read.
    /// </summary>
    private static void MapWorkflowOptions(Elsa3ConversionPlan plan)
    {
        if (plan.Definition.Options is not { } options)
            return;

        CheckConsumerUpdates(plan, options);
        if (plan.Request is { IsReusable: true, AlsoAsWorkflow: false })
            return;

        var incidentStrategy = IncidentStrategy(plan, options);
        if (plan.Request.IsReusable)
            plan.StartedIncidentStrategy = incidentStrategy;
        else
            plan.IncidentStrategy = incidentStrategy;
        CheckActivationStrategy(plan, options);
        CheckCommitStrategy(plan, options);
    }

    /// <summary>A reusable workflow's strategies only count for the workflow the import was asked to create for it, so the guidance says so.</summary>
    private static string Guidance(Elsa3ConversionPlan plan, string guidance) => plan.Request.IsReusable
        ? $"{guidance} This workflow is usable as an activity, and the option counts only because the import was asked to also create a workflow for it; without that request, the activity imports as it is."
        : guidance;

    /// <summary>
    /// A built-in incident strategy is pinned on the workflow; an omitted one leaves it to the Elsa 4 host's default, as
    /// Elsa 3 left it to its own host's default. Elsa 3 read a blank type name as no strategy.
    /// </summary>
    private static IncidentStrategyReference? IncidentStrategy(Elsa3ConversionPlan plan, Elsa3WorkflowOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.IncidentStrategyType))
            return null;

        var (typeName, assembly) = TypeReference(options.IncidentStrategyType);
        IncidentStrategyReference? strategy = null;
        if (IsElsa3Core(assembly))
        {
            strategy = typeName switch
            {
                "Elsa.Workflows.IncidentStrategies.FaultStrategy" => IncidentStrategyBuiltIns.FaultReference,
                "Elsa.Workflows.IncidentStrategies.ContinueWithIncidentsStrategy" => IncidentStrategyBuiltIns.ContinueWithIncidentsReference,
                _ => null
            };
        }
        if (strategy is null)
            plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(plan, Elsa3MigrationDiagnosticSeverity.Error,
                WorkflowOptionUnsupported, "The workflow's incident strategy is not an Elsa 3 built-in, so the converter cannot carry it over.",
                Guidance(plan, IncidentStrategyGuidance), "$.options.incidentStrategyType"));
        return strategy;
    }

    /// <summary>
    /// Elsa 4 has no per-workflow activation strategies: every start request starts a run. Elsa 3's Always strategy, and no strategy,
    /// mean the same, so they convert; any other strategy could block a start that Elsa 4 would let through, so it is refused.
    /// </summary>
    private static void CheckActivationStrategy(Elsa3ConversionPlan plan, Elsa3WorkflowOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ActivationStrategyType) || AllowsEveryStart(options.ActivationStrategyType))
            return;

        plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(plan, Elsa3MigrationDiagnosticSeverity.Error,
            WorkflowOptionUnsupported, "The workflow's activation strategy can refuse to start a run, and Elsa 4 has no per-workflow activation strategies.",
            Guidance(plan, ActivationStrategyGuidance), "$.options.activationStrategyType"));
    }

    /// <summary>
    /// Elsa 3.6.3's <c>AllowAlwaysStrategy</c>, or the name the migration export fixtures carry,
    /// <c>Elsa.Workflows.Activation.Strategies.AllowAlwaysStrategy</c>. No Elsa 3 type had that name, so Elsa 3 read it
    /// as no strategy (its <c>TypeJsonConverter</c> returns null for a type it cannot load) and allowed every start.
    /// </summary>
    private static bool AllowsEveryStart(string reference)
    {
        var (typeName, assembly) = TypeReference(reference);
        return IsElsa3Core(assembly) && typeName is
            "Elsa.Workflows.ActivationValidators.AllowAlwaysStrategy" or "Elsa.Workflows.Activation.Strategies.AllowAlwaysStrategy";
    }

    /// <summary>
    /// The workflow converts, and its persistence mode decides when a run's state is saved. A commit strategy is a host
    /// registration that names more points, so the warning leaves the mode to the author.
    /// </summary>
    private static void CheckCommitStrategy(Elsa3ConversionPlan plan, Elsa3WorkflowOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.CommitStrategyName))
            return;

        plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(plan, Elsa3MigrationDiagnosticSeverity.Warning,
            CommitStrategyNotCarried, "Elsa 4 has no commit strategies, so the converted workflow saves its state as its persistence mode decides.",
            CommitStrategyGuidance, "$.options.commitStrategyName"));
    }

    /// <summary>
    /// The commit strategy an activity names for itself (#6690). Unlike the workflow's, it also counted when the workflow ran
    /// as an activity, so it is reported in a reusable workflow too.
    /// </summary>
    private static void CheckCommitStrategy(Elsa3RewriteContext context)
    {
        if (!string.IsNullOrWhiteSpace(context.Activity.CustomProperties?.CommitStrategyName))
            context.Warning(CommitStrategyNotCarried,
                "Elsa 4 has no commit strategies, so this activity's own commit strategy is not carried over: the converted workflow saves its state as its persistence mode decides.",
                CommitStrategyGuidance, "customProperties.commitStrategyName");
    }

    /// <summary>
    /// Elsa 3 updated the consuming workflows of a reusable workflow on publish only when both options were on
    /// (<c>WorkflowReferenceUpdater</c>). Elsa 4 keeps a published workflow on its activity version (spec 221).
    /// </summary>
    private static void CheckConsumerUpdates(Elsa3ConversionPlan plan, Elsa3WorkflowOptions options)
    {
        if (options is not { UsableAsActivity: true, AutoUpdateConsumingWorkflows: true })
            return;

        plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(plan, Elsa3MigrationDiagnosticSeverity.Warning,
            ConsumersPinned, "Elsa 4 does not move the workflows that use this activity to a newer version of it when one is published.",
            ConsumersPinnedGuidance, "$.options.autoUpdateConsumingWorkflows"));
    }

    /// <summary>
    /// An Elsa 3 type reference: the type's full name and, when given, its assembly. Elsa 3 wrote
    /// <c>Namespace.Type, Assembly</c>; an export may add a version, culture and key, or name no assembly.
    /// </summary>
    private static (string TypeName, string? Assembly) TypeReference(string reference)
    {
        var parts = reference.Split(',', 3, StringSplitOptions.TrimEntries);
        return (parts[0], parts.Length > 1 ? parts[1] : null);
    }

    private static bool IsElsa3Core(string? assembly) =>
        assembly is null || string.Equals(assembly, Elsa3CoreAssembly, StringComparison.OrdinalIgnoreCase);
}
