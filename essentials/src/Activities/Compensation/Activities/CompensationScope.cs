using Elsa.Activities.Compensation.Internal;
using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Activities.Compensation.Activities;

/// <summary>
/// Runs named steps in order and, when a step faults, undoes the steps that completed: it absorbs the fault and runs
/// the compensation handlers of the completed steps one at a time, newest first, then completes with
/// <see cref="CompensatedOutcome"/>. A scope whose steps all complete finishes with <c>Done</c> and runs no handler.
/// </summary>
/// <remarks>
/// The workflow kernel does not run compensation yet (#6855), so the activity can be authored but not published. The
/// semantics are specified in <c>specs/250-native-compensation</c>, <c>specs/251-compensation-uncertainty</c>,
/// <c>specs/258-compensation-nesting</c> and <c>specs/261-compensation-qualification</c>.
/// </remarks>
[Activity(ActivityTypeKey, Icon = "Undo2")]
[ActivityStructure(StructureKind, StructureSchemaVersion, Mode = DesignerMode)]
[ActivityOutcome(ActivityOutcomes.Done)]
[ActivityOutcome(CompensatedOutcome)]
[ActivityChildSlot(
    StepSlotPrefix,
    "steps",
    "Steps",
    ActivityChildSlotCardinalities.Single,
    CollectionProperty = "steps",
    ChildProperty = "activity",
    LabelProperty = "name",
    SlotNameTemplate = StepSlotPrefix + "[{name}]")]
[ActivityChildSlot(
    CompensationSlotPrefix,
    "steps",
    "Compensations",
    ActivityChildSlotCardinalities.Single,
    CollectionProperty = "steps",
    ChildProperty = "compensation",
    LabelProperty = "name",
    SlotNameTemplate = CompensationSlotPrefix + "[{name}]")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class CompensationScope : CompositeActivity
{
    internal const string ActivityTypeKey = "Elsa.CompensationScope";
    internal const string Unavailable = "Compensation is unavailable on the workflow kernel. Replace this activity to publish the workflow.";

    public const string StructureKind = "elsa.compensation-scope.structure";
    public const string StructureSchemaVersion = "1.0.0";
    public const string DesignerMode = "compensation";
    public const string StepSlotPrefix = "CompensationScope.Step";
    public const string CompensationSlotPrefix = "CompensationScope.Compensation";

    /// <summary>The outcome a scope completes with after its handlers ran.</summary>
    public const string CompensatedOutcome = "Compensated";

    /// <summary>Builds the runtime slot name of a step's forward activity.</summary>
    public static string StepSlotName(string stepName) => $"{StepSlotPrefix}[{CompensationStepRules.Normalize(stepName)}]";

    /// <summary>Builds the runtime slot name of a step's compensation handler.</summary>
    public static string CompensationSlotName(string stepName) => $"{CompensationSlotPrefix}[{CompensationStepRules.Normalize(stepName)}]";

    /// <summary>
    /// When <c>true</c>, the scope faults with the step's fault after its handlers ran, instead of completing with
    /// <see cref="CompensatedOutcome"/>.
    /// </summary>
    [ActivityInput(Key = "faultAfterCompensation", DefaultValue = "false")]
    public bool FaultAfterCompensation { get; set; }

    /// <summary>
    /// How many times a handler runs for one entry, operator retries included, before the scope waits for an operator.
    /// Values below 1 count as 1.
    /// </summary>
    [ActivityInput(Key = "handlerMaxAttempts", DefaultValue = "3")]
    public int HandlerMaxAttempts { get; set; } = 3;

    /// <summary>
    /// When <c>true</c>, completing <c>Done</c> confirms the scope's entries instead of handing them to the enclosing
    /// scope, so nothing outside can undo them (spec 258 FR-309).
    /// </summary>
    [ActivityInput(Key = "confirmOnComplete", DefaultValue = "false")]
    public bool ConfirmOnComplete { get; set; }

    /// <summary>The longest wait between two automatic attempts, and the limit of the retry delay inputs (spec 261).</summary>
    public static readonly TimeSpan MaxHandlerRetryDelay = TimeSpan.FromHours(24);

    /// <summary>The default of <see cref="HandlerRetryBackoffMultiplier"/>.</summary>
    public const double DefaultHandlerRetryBackoffMultiplier = 2;

    /// <summary>The default of <see cref="HandlerRetryMaxDelay"/>: 5 minutes.</summary>
    public static readonly TimeSpan DefaultHandlerRetryMaxDelay = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long the scope waits before a failed handler's second attempt (spec 261). Zero, the default, retries at once,
    /// as before. A wait is a minimum: the retry runs at the first outbox sweep after it, every 10 seconds by default.
    /// </summary>
    [ActivityInput(Key = "handlerRetryDelay", DefaultValue = "00:00:00", DefaultSyntax = "Literal")]
    public TimeSpan? HandlerRetryDelay { get; set; }

    /// <summary>How much each further wait grows: the wait before attempt n+1 is the delay times this to the power n−1. At least 1.</summary>
    [ActivityInput(Key = "handlerRetryBackoffMultiplier", DefaultValue = "2", DefaultSyntax = "Literal")]
    public double? HandlerRetryBackoffMultiplier { get; set; }

    /// <summary>The longest any one wait may be, at most 24 hours.</summary>
    [ActivityInput(Key = "handlerRetryMaxDelay", DefaultValue = "00:05:00", DefaultSyntax = "Literal")]
    public TimeSpan? HandlerRetryMaxDelay { get; set; }

    public override void Execute(CompositeContext context) => throw new NotSupportedException(Unavailable);

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child) =>
        throw new NotSupportedException(Unavailable);
}
