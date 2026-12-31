using Elsa.Primitives.Versioning;

namespace Elsa.Activities.Design.Core.Reconciliation;

/// <summary>
/// Computes the stable ids the activity reconciler assigns to the definitions and versions an
/// <see cref="IActivityReconciliationSource"/> contributes. A source can call this to know an entry's
/// version id ahead of reconciliation, for example to reference that activity from a workflow it also contributes.
/// </summary>
public static class ActivityCatalogStableIds
{
    /// <summary>The longest version id the runtime can store with a published activity.</summary>
    public const int VersionIdMaximumLength = 128;

    /// <summary>
    /// Returns the definition id for an activity type key, or <c>null</c> when the key is blank.
    /// Used when an entry does not carry its own <c>Id</c>.
    /// </summary>
    public static string? DefinitionId(string activityTypeKey)
    {
        if (string.IsNullOrWhiteSpace(activityTypeKey))
            return null;

        return ActivityStableIdFormula.DefinitionId(activityTypeKey);
    }

    /// <summary>
    /// Returns the version id, such as <c>Elsa.WriteLine@4.0.0</c>, or <c>null</c> when the key is blank. Build metadata
    /// is not part of the id.
    /// </summary>
    /// <exception cref="ArgumentException">The version is not valid SemVer.</exception>
    public static string? VersionId(string activityTypeKey, string version)
    {
        if (string.IsNullOrWhiteSpace(activityTypeKey))
            return null;

        if (!SemVer.TryParse(version, out _))
            throw new ArgumentException($"'{version}' is not a valid semantic version.", nameof(version));

        return ActivityStableIdFormula.VersionId(activityTypeKey, version);
    }

    /// <summary>Reads the activity type key and version back from an id <see cref="VersionId"/> returned.</summary>
    internal static bool TryParseVersionId(string versionId, out string activityTypeKey, out SemVer version)
    {
        var separator = versionId.LastIndexOf(ActivityStableIdFormula.VersionSeparator);
        activityTypeKey = separator > 0 ? versionId[..separator] : string.Empty;
        version = default;
        return separator > 0 && SemVer.TryParse(versionId[(separator + 1)..], out version);
    }
}
