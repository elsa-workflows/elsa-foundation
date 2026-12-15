using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.UserTasks;

internal sealed class UserTaskInputConstraint : IActivityInputSourceConstraintProvider, IRegisteredActivityInputValidator
{
    private const string Refusal = "actor-user-task.literal-required";
    private const string Guidance = "Enter a plain value for this Actor user task field.";

    public ValueTask<ActivityDataInputConstraint?> GetConstraintAsync(IActivityDefinitionVersion activityVersion,
        string inputKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsTask(activityVersion)) return ValueTask.FromResult<ActivityDataInputConstraint?>(null);

        ActivityDataInputConstraint? constraint = inputKey switch
        {
            nameof(CreateUserTask.Actions) or nameof(CreateUserTask.OptionalFormActions) or nameof(CreateUserTask.Prefill) =>
                new("Actor User Tasks", ["Literal", "Object"], Refusal, Guidance),
            nameof(CreateUserTask.Title) or nameof(CreateUserTask.Description) or nameof(CreateUserTask.AssigneeId) or
                nameof(CreateUserTask.GroupId) or nameof(CreateUserTask.FormId) or nameof(CreateUserTask.FormVersion) =>
                new("Actor User Tasks", ["Literal"], Refusal, Guidance),
            _ => null
        };
        return ValueTask.FromResult(constraint);
    }

    public (string Input, string Reason)? Validate(ExecutableNode node)
    {
        if (node.ActivityType != CreateUserTask.ActivityType) return null;

        const string actions = nameof(CreateUserTask.Actions);
        if (node.InputBindings.GetValueOrDefault(actions) is not
            { Source: RuntimeInputBindingSource.Literal, LiteralValue: { ValueKind: JsonValueKind.Array } values } ||
            values.GetArrayLength() == 0 || values.EnumerateArray().Any(value =>
                value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString())))
            return (actions, "Set the user task actions to a fixed list of action names.");

        foreach (var binding in node.InputBindings.Values)
            if (binding.Source != RuntimeInputBindingSource.Literal || IsProtected(binding.EffectivePolicy) ||
                binding.Literal is { } literal && IsProtected(literal.Policy))
                return (binding.InputKey, "Use a plain literal for a user task field.");

        return null;
    }

    private static bool IsProtected(ValueProtectionPolicy policy) =>
        policy.HidesValue() || policy.RedactionMode is not null || policy.RetentionPolicy is not null ||
        policy.Storage is DurableValueStorage.External or DurableValueStorage.Custom;

    private static bool IsTask(IActivityDefinitionVersion version)
    {
        static bool Matches(string? type) => type == CreateUserTask.ActivityType || type == typeof(CreateUserTask).FullName;

        try
        {
            if (Matches(version.Definition.ActivityTypeKey)) return true;
        }
        catch (ArgumentNullException)
        {
            // Projected catalog versions can omit the definition navigation.
        }

        return version.DescriptorPayload is { ValueKind: JsonValueKind.Object } payload &&
            payload.EnumerateObject().Any(property => property.Name.Equals("typeAlias", StringComparison.OrdinalIgnoreCase) &&
                property.Value is { ValueKind: JsonValueKind.String } alias && Matches(alias.GetString()));
    }
}
