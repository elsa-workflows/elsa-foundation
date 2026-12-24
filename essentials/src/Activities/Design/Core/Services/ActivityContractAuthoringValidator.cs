using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;

namespace Elsa.Activities.Design.Core.Services;

/// <summary>
/// Admits mutable public contracts only through the activated capability catalog. An authored contract member accepts
/// null whatever its type (ADR 0045 §2), so nullability is not a capability this validator checks.
/// </summary>
public sealed class ActivityContractAuthoringValidator(IActivityContractCapabilityCatalog catalog)
{
    public IReadOnlyList<ActivityDiagnostic> Validate(
        ActivityContract contract,
        ActivityDiagnosticSubject subject)
    {
        var capabilities = catalog.Types.ToDictionary(x => x.Alias, StringComparer.Ordinal);
        var diagnostics = new List<ActivityDiagnostic>();
        for (var index = 0; index < contract.Inputs.Count; index++)
        {
            var input = contract.Inputs[index];
            ValidateMember(input.ReferenceKey, input.Type, input.StorageDriverKey, $"/contract/inputs/{index}", subject, capabilities, diagnostics);
            if (input.IsRequired && input.Default is not null)
                diagnostics.Add(Diagnostic("VF-ACT-014", "A member with a default is optional.", subject,
                    $"/contract/inputs/{index}/isRequired", input.ReferenceKey));
        }

        for (var index = 0; index < contract.Outputs.Count; index++)
        {
            var output = contract.Outputs[index];
            ValidateMember(output.ReferenceKey, output.Type, output.StorageDriverKey, $"/contract/outputs/{index}", subject, capabilities, diagnostics);
        }

        return ActivityDiagnosticOrderer.Order(diagnostics);
    }

    public IReadOnlyList<ActivityDiagnostic> ValidateTypeReference(
        Elsa.Primitives.Models.TypeReference type,
        string storageDriverKey,
        ActivityDiagnosticSubject subject,
        string jsonPointer,
        string referenceKey)
    {
        var capabilities = catalog.Types.ToDictionary(x => x.Alias, StringComparer.Ordinal);
        var diagnostics = new List<ActivityDiagnostic>();
        ValidateMember(referenceKey, type, storageDriverKey, jsonPointer, subject, capabilities, diagnostics);
        return ActivityDiagnosticOrderer.Order(diagnostics);
    }

    private static void ValidateMember(
        string referenceKey,
        Elsa.Primitives.Models.TypeReference type,
        string storageDriverKey,
        string pointer,
        ActivityDiagnosticSubject subject,
        IReadOnlyDictionary<string, ActivityContractTypeCapability> capabilities,
        ICollection<ActivityDiagnostic> diagnostics)
    {
        if (!capabilities.TryGetValue(type.Alias, out var capability))
        {
            diagnostics.Add(Diagnostic(
                "activity.contract.type-unavailable",
                "The selected type alias is not available for contract authoring.",
                subject,
                $"{pointer}/type/alias",
                referenceKey));
            return;
        }

        if (!capability.SupportedCollectionKinds.Contains(type.CollectionKind))
            diagnostics.Add(Diagnostic(
                "activity.contract.collection-kind-unavailable",
                "The selected collection kind is not supported for this type.",
                subject,
                $"{pointer}/type/collectionKind",
                referenceKey));
        if (!capability.SupportsDurability || !capability.CompatibleStorageDriverKeys.Contains(storageDriverKey))
            diagnostics.Add(Diagnostic(
                "activity.contract.storage-driver-unavailable",
                "The selected durable storage driver is not compatible with this type.",
                subject,
                $"{pointer}/storageDriverKey",
                referenceKey));
    }

    private static ActivityDiagnostic Diagnostic(
        string code,
        string message,
        ActivityDiagnosticSubject subject,
        string jsonPointer,
        string referenceKey) => new(
        code,
        ActivityDiagnosticSeverity.Error,
        message,
        subject,
        new(JsonPointer: jsonPointer, ReferenceKey: referenceKey),
        Metadata: new Dictionary<string, string>());
}
