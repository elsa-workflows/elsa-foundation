namespace Elsa.Activities.Design.Reconciliation.Clr.Options;

/// <summary>Options for the source that puts the installed activities in the activity catalog.</summary>
public sealed class ClrReconciliationOptions
{
    /// <summary>
    /// The source identity recorded on every contributed row. Hosts that share a catalog but install different
    /// activities need different identities.
    /// </summary>
    public string SourceId { get; set; } = "installed-activities";
}
