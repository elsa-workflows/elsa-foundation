namespace Elsa.Activities.Compensation.Activities;

/// <summary>
/// Starts recovery explicitly: the nearest enclosing compensation scope stops its running step, which holds this
/// activity, and undoes the completed work newest first, as after a fault. The scope completes <c>Compensated</c>.
/// </summary>
/// <remarks>
/// <para>
/// The stopped step is journaled as uncertain, because it may have had an effect: it is undone when it has a handler.
/// With <see cref="Scope"/> set to an outer scope's node id, every scope in between compensates itself first, then
/// faults with <c>compensation.scope.compensate-requested</c>, until the named scope recovers.
/// </para>
/// <para>
/// A Compensate during recovery, or inside a handler, changes nothing: there is no recovery of recovery. Publishing
/// refuses one inside a handler or one that cannot reach its target. See <c>specs/258-compensation-nesting</c>.
/// </para>
/// </remarks>
[ActivityPalette(AncestorActivityTypes = [CompensationScope.ActivityTypeKey], Description = "Compensate requires an enclosing Compensation Scope.")]
[Activity(ActivityTypeKey, Icon = "Undo")]
public sealed class Compensate : IActivity
{
    internal const string ActivityTypeKey = "Elsa.Compensate";

    /// <summary>Asks Studio for the target picker that lists the enclosing compensation scopes (spec 258 FR-320).</summary>
    public const string TargetUIHint = "compensation-compensate-target";

    /// <summary>The node id of the enclosing compensation scope that should recover; blank means the nearest one.</summary>
    [ActivityInput(Key = "scope", UIHint = TargetUIHint)]
    public string? Scope { get; set; }

    /// <summary>Why recovery was asked for, kept with the request.</summary>
    [ActivityInput(Key = "reason")]
    public string? Reason { get; set; }

    public ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        throw new NotSupportedException(CompensationScope.Unavailable);
}
