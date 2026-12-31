using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// The parts of an activity contract that make it a different contract when they change. An addition that is absent or
/// false is left out, so a contract that doesn't use it keeps its fingerprint.
/// </summary>
internal sealed record ActivityContractFingerprint(
    string ActivityTypeKey,
    string ContractVersion,
    string DescriptorKind,
    JsonElement DescriptorPayload,
    IEnumerable<ActivityContractFingerprint.Input> Inputs,
    ActivityContractFingerprint.ActivityResult Result,
    IEnumerable<string> Outcomes,
    ActivityActivationRequirement Activation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    SideEffectProfile SideEffectProfile,
    [property: JsonPropertyName(nameof(ActivityContract.SupportsBackgroundExecution)), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool SupportsBackgroundExecution,
    [property: JsonPropertyName(nameof(ActivityContract.AccessesUndeclaredVariables)), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool AccessesUndeclaredVariables,
    [property: JsonPropertyName(nameof(ActivityContract.AccessesWorkflowState)), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool AccessesWorkflowState)
{
    // Every contract that is read from a database computes its fingerprint again.
    private static readonly JsonHashContract<ActivityContractFingerprint> ContractHash =
        JsonHashInput.CreateContract<ActivityContractFingerprint>();

    public static string Compute(ActivityContract contract) => "sha256:" + ContractHash.Hash(new(
        contract.ActivityTypeKey,
        contract.ContractVersion,
        contract.DescriptorKind,
        contract.DescriptorPayload,
        contract.Inputs.Values.OrderBy(input => input.Key, StringComparer.Ordinal).Select(Input.From),
        ActivityResult.From(contract.Result),
        contract.Outcomes.Order(StringComparer.Ordinal),
        contract.Activation,
        contract.SideEffectProfile,
        contract.SupportsBackgroundExecution,
        contract.AccessesUndeclaredVariables,
        contract.AccessesWorkflowState));

    internal sealed record Input(
        [property: JsonPropertyName("Key")] string Key,
        [property: JsonPropertyName("Type")] ValueTypeDescriptor Type,
        [property: JsonPropertyName("IsRequired")] bool IsRequired,
        [property: JsonPropertyName("IsNullable")] bool IsNullable,
        [property: JsonPropertyName("HasDefault")] bool HasDefault,
        [property: JsonPropertyName("DefaultValue")] JsonElement? DefaultValue,
        [property: JsonPropertyName("Policy")] ActivityValuePolicy Policy,
        [property: JsonPropertyName("IsCredential"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsCredential,
        [property: JsonPropertyName("IsStructureInput"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsStructureInput,
        [property: JsonPropertyName("ConnectionType"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ConnectionType,
        [property: JsonPropertyName("VariableReference"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActivityInputVariableReference? VariableReference)
    {
        public static Input From(ActivityInputContract input) => new(
            input.Key, input.Type, input.IsRequired, input.IsNullable, input.HasDefault, input.DefaultValue, input.Policy,
            input.IsCredential, input.IsStructureInput, input.ConnectionType, input.VariableReference);
    }

    internal sealed record ActivityResult(
        [property: JsonPropertyName("Type")] ValueTypeDescriptor Type,
        [property: JsonPropertyName("IsRequired")] bool IsRequired,
        [property: JsonPropertyName("Policy")] ActivityValuePolicy Policy,
        IEnumerable<ResultProjection> Projections,
        [property: JsonPropertyName("SourceRepresentation"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ValueRepresentation? SourceRepresentation)
    {
        public static ActivityResult From(ActivityResultContract result) => new(
            result.Type, result.IsRequired, result.Policy,
            result.Projections.Values.OrderBy(projection => projection.Key, StringComparer.Ordinal).Select(ResultProjection.From),
            result.SourceRepresentation);
    }

    internal sealed record ResultProjection(
        [property: JsonPropertyName("Key")] string Key,
        [property: JsonPropertyName("Path")] string Path,
        [property: JsonPropertyName("Type")] ValueTypeDescriptor Type,
        [property: JsonPropertyName("IsRequired")] bool IsRequired,
        [property: JsonPropertyName("Policy")] ActivityValuePolicy Policy,
        [property: JsonPropertyName("SourceRepresentation"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ValueRepresentation? SourceRepresentation)
    {
        public static ResultProjection From(ActivityResultProjectionContract projection) => new(
            projection.Key, projection.Path, projection.Type, projection.IsRequired, projection.Policy, projection.SourceRepresentation);
    }
}
