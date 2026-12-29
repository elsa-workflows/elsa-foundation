namespace Elsa.Activities;

/// <summary>
/// Declares that an activity completes with one outcome per case of a child-slot collection, named after the case's
/// label (the slot's <c>LabelProperty</c>). A Switch is the classic case: it ends on the label of the case it ran, or
/// on Done when that label is blank. With <see cref="EveryMatchMode"/> set, the activity ends on every matching case's
/// label at once when its structure's <see cref="ModeProperty"/> holds that mode. The catalog advertises it in the
/// <c>elsa.outcomes</c> design facet, so a studio built on the catalog can show the outcomes without knowing the
/// activity (spec 1256).
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class ActivityCaseOutcomesAttribute(string slotName) : Attribute
{
    /// <summary>The name of the child slot whose cases each give one outcome.</summary>
    public string SlotName { get; } = !string.IsNullOrWhiteSpace(slotName)
        ? slotName
        : throw new ArgumentException("A slot name is required.", nameof(slotName));

    /// <summary>The structure property that holds the case-selection mode; null when the activity has no modes.</summary>
    public string? ModeProperty { get; init; }

    /// <summary>The mode in which every matching case's label is selected at once; null when only one case is ever selected.</summary>
    public string? EveryMatchMode { get; init; }
}
