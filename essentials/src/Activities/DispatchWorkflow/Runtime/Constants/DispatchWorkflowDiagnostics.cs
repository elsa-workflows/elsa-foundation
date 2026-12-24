using System.Globalization;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Constants;

/// <summary>Allow-listed diagnostic fields for waited child terminal results.</summary>
public static class DispatchWorkflowDiagnostics
{
    public const string CodeKey = "code";
    public const string CategoryKey = "category";
    public const string SummaryKey = "summary";
    public const string IncidentCountKey = "incidentCount";
    public const string IncidentIdsTruncatedKey = "incidentIdsTruncated";
    public const string IncidentIdPrefix = "incidentId.";
    public const string DeliveryIncidentIdKey = "incidentId";
    public const string Category = "execution";
    public const string DeliveryCategory = "delivery";
    public const string FaultedCode = "child-workflow-faulted";
    public const string CancelledCode = "child-workflow-cancelled";
    public const string DispatchFailedCode = "child-start-delivery-failed";
    public const string FaultedSummary = "The child workflow faulted.";
    public const string CancelledSummary = "The child workflow was cancelled.";
    public const string DispatchFailedSummary = "The child workflow could not be started.";
    public const int MaximumIncidentIds = 32;

    /// <summary>The run-time warning a resumed dispatch reports when it left child outputs out of <c>Output</c>.</summary>
    public const string ChildOutputWithheldCode = "dispatch.child-output-withheld";

    /// <summary>The warning <c>Details</c> key that lists the withheld output names, ordinal, joined with <c>", "</c>.</summary>
    public const string WithheldOutputsKey = "outputs";

    /// <summary>
    /// The fault of a dispatch whose target expression names no workflow it may start (spec 1255 FR-008). Its message
    /// carries one reason: <see cref="NoIdReason"/>, <see cref="NotPublishedReason"/>, <see cref="AmbiguousReason"/> or
    /// <see cref="RepublishNeededReason"/>.
    /// </summary>
    public const string TargetNotEligibleCode = "dispatch.target-not-eligible";
    public const string NoIdReason = "no-id";
    public const string NotPublishedReason = "not-published";
    public const string AmbiguousReason = "ambiguous";
    public const string RepublishNeededReason = "republish-needed";

    /// <summary>The longest part of a chosen id a fault message repeats.</summary>
    public const int MaximumTargetIdLength = 200;

    /// <summary>The draft-validation finding for a target given by an expression (spec 1255 FR-017).</summary>
    public const string ComputedTargetFindingType = "DispatchWorkflow/ComputedTarget";

    /// <summary>The note on the target field (spec 1255 FR-017). The generic editor shows an input's description.</summary>
    public const string ComputedTargetFieldNote =
        "Pick a workflow from the list, or give its definition id with an expression. With an expression: the workflow is chosen when this step runs. " +
        "It can be any workflow published in this tenant, so check a value that comes from a request or from data. " +
        "The version published at that moment runs; a workflow picked from the list keeps the version pinned when this workflow was published. " +
        "Nothing is checked at publication: a value that names no published workflow faults the step.";

    /// <summary>The text of the <see cref="ComputedTargetFindingType"/> warning for one node (spec 1255 FR-017).</summary>
    public static string ComputedTargetWarning(string nodeId) =>
        $"Dispatch Workflow '{nodeId}' chooses the workflow to start with an expression. Three things differ from picking a workflow from the list. " +
        "(1) Reach. The expression can start any workflow published in this tenant. When its value comes from a request or from data, whoever supplies that value chooses the workflow. " +
        "Check the value first, for example against the ids you expect. " +
        "(2) Version. The step starts the version that is published when the step runs. A workflow picked from the list keeps the version that was published when this workflow was published. " +
        "Example: 'acme-handle-order' is republished; a step that picked it from the list keeps starting the earlier version until this workflow is published again, " +
        "and a step that gets 'acme-handle-order' from an expression starts the new version on its next run. " +
        "(3) Nothing is checked at publication. Whether the workflow exists, and whether it declares the inputs this step passes, is only known when the step runs. " +
        "A value that names no published workflow faults the step.";

    internal static IReadOnlyDictionary<string, string> Faulted(IReadOnlyCollection<string> incidentIds, int? incidentCount = null)
    {
        ArgumentNullException.ThrowIfNull(incidentIds);
        var sortedIds = incidentIds
            .Select(ValidateIncidentId)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var metadata = Fixed(FaultedCode, FaultedSummary);
        var count = incidentCount ?? sortedIds.Length;
        metadata[IncidentCountKey] = count.ToString(CultureInfo.InvariantCulture);
        metadata[IncidentIdsTruncatedKey] = count > MaximumIncidentIds ? "true" : "false";
        for (var index = 0; index < Math.Min(sortedIds.Length, MaximumIncidentIds); index++)
            metadata[IncidentKey(index)] = sortedIds[index];
        return metadata;
    }

    internal static IReadOnlyDictionary<string, string> Cancelled() =>
        Fixed(CancelledCode, CancelledSummary);

    internal static IReadOnlyDictionary<string, string> DispatchFailed(string incidentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(incidentId);
        var metadata = Fixed(DispatchFailedCode, DispatchFailedSummary, DeliveryCategory);
        metadata[DeliveryIncidentIdKey] = incidentId.Trim();
        return metadata;
    }

    internal static void ValidateFaulted(IReadOnlyDictionary<string, string> metadata)
    {
        ValidateFixed(metadata, FaultedCode, FaultedSummary, allowIncidentIds: true);
        if (!metadata.TryGetValue(IncidentCountKey, out var incidentCountValue) ||
            !int.TryParse(incidentCountValue, NumberStyles.None, CultureInfo.InvariantCulture, out var incidentCount) ||
            incidentCount < 0 ||
            !metadata.TryGetValue(IncidentIdsTruncatedKey, out var truncatedValue) ||
            truncatedValue is not ("true" or "false"))
        {
            throw new ArgumentException("Fault diagnostics require invariant incident count and truncation fields.", nameof(metadata));
        }

        var incidentEntries = metadata
            .Where(item => item.Key.StartsWith(IncidentIdPrefix, StringComparison.Ordinal))
            .OrderBy(item => item.Key, StringComparer.Ordinal)
            .ToArray();
        var expectedEntryCount = Math.Min(incidentCount, MaximumIncidentIds);
        var expectedTruncated = incidentCount > MaximumIncidentIds ? "true" : "false";
        if (incidentEntries.Length != expectedEntryCount || !StringComparer.Ordinal.Equals(truncatedValue, expectedTruncated))
            throw new ArgumentException("Fault diagnostic incident count or truncation fields conflict with the indexed identifiers.", nameof(metadata));

        var incidentIds = new string[incidentEntries.Length];
        for (var index = 0; index < incidentEntries.Length; index++)
        {
            if (!StringComparer.Ordinal.Equals(incidentEntries[index].Key, IncidentKey(index)))
                throw new ArgumentException("Fault diagnostic incident identifiers must use contiguous canonical indexes.", nameof(metadata));
            incidentIds[index] = ValidateIncidentId(incidentEntries[index].Value);
        }

        if (!incidentIds.SequenceEqual(incidentIds.Order(StringComparer.Ordinal), StringComparer.Ordinal) ||
            incidentIds.Distinct(StringComparer.Ordinal).Count() != incidentIds.Length)
        {
            throw new ArgumentException("Fault diagnostic incident identifiers must be unique and ordinally sorted.", nameof(metadata));
        }
    }

    internal static void ValidateCancelled(IReadOnlyDictionary<string, string> metadata) =>
        ValidateFixed(metadata, CancelledCode, CancelledSummary, allowIncidentIds: false);

    internal static void ValidateDispatchFailed(IReadOnlyDictionary<string, string> metadata)
    {
        ValidateFixed(metadata, DispatchFailedCode, DispatchFailedSummary, allowIncidentIds: false, DeliveryCategory, DeliveryIncidentIdKey);
        if (!metadata.TryGetValue(DeliveryIncidentIdKey, out var incidentId) || string.IsNullOrWhiteSpace(incidentId))
            throw new ArgumentException("Dispatch-failed diagnostics require one safe incident identity.", nameof(metadata));
    }

    private static Dictionary<string, string> Fixed(string code, string summary, string category = Category) =>
        new(StringComparer.Ordinal)
        {
            [CodeKey] = code,
            [CategoryKey] = category,
            [SummaryKey] = summary
        };

    private static void ValidateFixed(
        IReadOnlyDictionary<string, string> metadata,
        string code,
        string summary,
        bool allowIncidentIds,
        string category = Category,
        string? additionalAllowedKey = null)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (!metadata.TryGetValue(CodeKey, out var actualCode) || !StringComparer.Ordinal.Equals(actualCode, code) ||
            !metadata.TryGetValue(CategoryKey, out var actualCategory) || !StringComparer.Ordinal.Equals(actualCategory, category) ||
            !metadata.TryGetValue(SummaryKey, out var actualSummary) || !StringComparer.Ordinal.Equals(actualSummary, summary) ||
            metadata.Keys.Any(key =>
                !StringComparer.Ordinal.Equals(key, CodeKey) &&
                !StringComparer.Ordinal.Equals(key, CategoryKey) &&
                !StringComparer.Ordinal.Equals(key, SummaryKey) &&
                !StringComparer.Ordinal.Equals(key, additionalAllowedKey) &&
                (!allowIncidentIds || !StringComparer.Ordinal.Equals(key, IncidentCountKey)) &&
                (!allowIncidentIds || !StringComparer.Ordinal.Equals(key, IncidentIdsTruncatedKey)) &&
                (!allowIncidentIds || !key.StartsWith(IncidentIdPrefix, StringComparison.Ordinal))))
        {
            throw new ArgumentException("DispatchWorkflow terminal diagnostics contain unsupported or noncanonical fields.", nameof(metadata));
        }
    }

    private static string IncidentKey(int index) => $"{IncidentIdPrefix}{index:D3}";

    private static string ValidateIncidentId(string incidentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(incidentId);
        return incidentId.Trim();
    }
}
