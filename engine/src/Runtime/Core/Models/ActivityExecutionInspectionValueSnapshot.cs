using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>One recorded value of an activity execution, without the value itself.</summary>
/// <param name="CaptureMode">Whether the value is stored and can be read apart from this record.</param>
internal sealed record ActivityExecutionInspectionValueSnapshot(
    string EvidenceId,
    string Name,
    ActivityExecutionInspectionValueSubject Subject,
    RuntimePayloadCaptureMode CaptureMode,
    RuntimeValueTypeDescriptor? Type,
    DateTimeOffset CapturedAt,
    string CaptureReason,
    bool IsSensitive,
    IReadOnlyDictionary<string, string> Metadata,
    string? InputKey = null)
{
    /// <summary>
    /// Adds the withheld marker to a snapshot's metadata: the <see cref="WithheldValueKind"/> and, for a secret
    /// reference, its name. A reference name is not a value. Returns <paramref name="metadata"/> unchanged when nothing
    /// was withheld.
    /// </summary>
    public static IReadOnlyDictionary<string, string> MarkWithheld(
        IReadOnlyDictionary<string, string> metadata,
        WithheldValue? withheld)
    {
        if (withheld is null)
            return metadata;

        var marked = new Dictionary<string, string>(metadata, StringComparer.Ordinal)
        {
            [RuntimeMetadataKeys.WithheldKind] = withheld.Kind.ToString()
        };
        if (withheld.Secret is { } secret)
            marked[RuntimeMetadataKeys.SecretReferenceName] = secret.Name;
        return marked;
    }
}

internal enum ActivityExecutionInspectionValueSubject
{
    ActivityInput,
    ActivityOutput,

    /// <summary>The value one variable write wrote (spec 1221 FR-025).</summary>
    VariableWrite
}
