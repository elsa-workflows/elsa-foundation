namespace Elsa3.Activities.Design.Import.Contracts;

/// <summary>
/// Tells the analyzer which Elsa 3 activity types are triggers, so a reusable workflow is refused only for a real start
/// trigger (spec 246 D-6). On a non-trigger (a WriteLine, an If, a Flowchart, a ported custom activity, …) Elsa 3's
/// <c>canStartWorkflow</c> only picks a flowchart's start node, which conversion keeps (spec 248). The Elsa3Mapping feature
/// implements it over the activity map and the activity catalog; without an implementation every flagged activity counts
/// as a trigger.
/// </summary>
public interface IReusableActivityTriggerClassifier
{
    /// <summary>
    /// Whether <paramref name="elsa3ActivityType"/> is a trigger: true or false for a known Elsa 3 type or one that
    /// resolves to an Elsa 4 activity, null for one that resolves to nothing (an unported custom activity). The analyzer
    /// lets an unknown type through, so conversion reports it as unmapped alongside the definition's other findings.
    /// </summary>
    ValueTask<bool?> IsTriggerAsync(string elsa3ActivityType, CancellationToken cancellationToken = default);
}
