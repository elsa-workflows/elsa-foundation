using System.Collections.Frozen;
using System.Text.Json;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

internal static class RegisteredInputAdmission
{
    internal static Native.ActivityFault? Check(ExecutableNode node, ActivityRegistration registration, bool isInClosedScope)
    {
        if (registration.BeforeExecution is not { } check) return null;

        var sensitiveInputs = registration.Descriptor.Inputs.Where(input => input.IsSensitive || input.IsCredential)
            .Select(input => input.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bindings = node.InputBindings.ToFrozenDictionary(pair => pair.Key,
            pair => Describe(pair.Value, sensitiveInputs.Contains(pair.Key)), StringComparer.Ordinal);
        var literals = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var key in check.LiteralInputKeys)
        {
            if (bindings.GetValueOrDefault(key) is { Source: ActivityInputSource.Literal, IsProtected: false } &&
                node.InputBindings[key].LiteralValue is { } literal)
                literals[key] = literal;
        }

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in check.MetadataKeys)
            if (node.Metadata.TryGetValue(key, out var value)) metadata[key] = value;

        var facts = new ActivityPreExecutionContext(node.ExecutableNodeId, isInClosedScope, bindings,
            literals.ToFrozenDictionary(StringComparer.Ordinal), metadata.ToFrozenDictionary(StringComparer.Ordinal));
        try
        {
            return check.Check(facts) is { } refusal
                ? new Native.ActivityFault(refusal.Code, refusal.Message) { Category = refusal.Category, FaultType = refusal.FaultType }
                : null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new("hosted.pre-execution-invalid", "The installed activity could not validate its compiled input sources.");
        }
    }

    private static ActivityInputSourceFacts Describe(RuntimeInputBinding binding, bool sensitive)
    {
        var source = binding.Source switch
        {
            RuntimeInputBindingSource.Literal => ActivityInputSource.Literal,
            RuntimeInputBindingSource.Expression => ActivityInputSource.Expression,
            RuntimeInputBindingSource.WorkflowRequest or RuntimeInputBindingSource.WorkflowRequestMember => ActivityInputSource.WorkflowInput,
            RuntimeInputBindingSource.VariableRead or RuntimeInputBindingSource.VariableMember => ActivityInputSource.Variable,
            RuntimeInputBindingSource.ActivityResult or RuntimeInputBindingSource.ActivityResultMember => ActivityInputSource.ActivityResult,
            RuntimeInputBindingSource.SecretRead => ActivityInputSource.Secret,
            _ => throw new InvalidOperationException("The compiled activity input source is unknown.")
        };
        return new(source, source == ActivityInputSource.Secret || sensitive ||
            IsProtected(binding.EffectivePolicy) || binding.Literal is { } literal && IsProtected(literal.Policy));
    }

    private static bool IsProtected(ValueProtectionPolicy policy) =>
        policy.HidesValue() || policy.RedactionMode is not null || policy.RetentionPolicy is not null ||
        policy.Storage is DurableValueStorage.External or DurableValueStorage.Custom;
}
