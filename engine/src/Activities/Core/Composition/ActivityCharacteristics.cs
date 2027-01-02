namespace Elsa.Activities.Composition;

public enum Aggregation { Any, All }
public enum Answer { Unknown, No, Yes }

public abstract record Characteristic<TValue>(string Key, string DisplayName, string Description);

public abstract record BooleanCharacteristic(
    string Key, string DisplayName, string Description, Aggregation Aggregation)
    : Characteristic<bool>(Key, DisplayName, Description)
{
    public Answer Decisive => Aggregation == Aggregation.Any ? Answer.Yes : Answer.No;

    public Answer Combine(IEnumerable<Answer> values)
    {
        var result = Aggregation == Aggregation.Any ? Answer.No : Answer.Yes;
        foreach (var value in values)
        {
            if (value == Decisive) return Decisive;
            if (value == Answer.Unknown) result = Answer.Unknown;
        }
        return result;
    }
}

/// <summary>Can this invocation establish a durable wait in the caller's run?</summary>
public sealed record MaySuspend() : BooleanCharacteristic(
    MaySuspend.Id, "May suspend", "Can this invocation establish a durable wait in the caller's run?", Aggregation.Any)
{
    public const string Id = "elsa.may-suspend";
}

/// <summary>Whether the engine permits replay of every participating activity from the same commit.</summary>
public sealed record ReplaySafe() : BooleanCharacteristic(
    "elsa.replay-safe", "Replay safe", "Does the engine permit replay from the same commit?", Aggregation.All);

public sealed record MayHaveExternalEffects() : BooleanCharacteristic(
    "elsa.may-have-external-effects", "May have external effects", "Can this work affect a system outside the workflow engine?", Aggregation.Any);

public sealed record MayRunInBackground() : BooleanCharacteristic(
    "elsa.may-run-in-background", "May run in background", "Can any step run on a background worker?", Aggregation.Any);

public sealed record MayStartWorkflow() : BooleanCharacteristic(
    "elsa.may-start-workflow", "May start a workflow", "Can this work request another workflow run?", Aggregation.Any);

public sealed record Fact(Answer Value, string Reason)
{
    /// <summary>Optional author guidance for preserving this answer when changing inputs.</summary>
    public string? Condition { get; init; }
    public Answer Value { get; } = Enum.IsDefined(Value) ? Value : throw new ArgumentOutOfRangeException(nameof(Value));
}

/// <summary>Reads configured Boolean inputs without executing expressions. Null means the value is unknown.</summary>
public interface ICharacteristicInputs
{
    bool? Boolean(string key, bool? whenMissing = null);
}

/// <summary>Describes an inline invocation without activating the activity.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public abstract class CharacteristicDeclarationAttribute : Attribute
{
    public abstract BooleanCharacteristic Definition { get; }
    public abstract Fact Inspect(ICharacteristicInputs inputs);
}

public sealed class CharacteristicAttribute<T>(bool value, string reason) : CharacteristicDeclarationAttribute
    where T : BooleanCharacteristic, new()
{
    public override BooleanCharacteristic Definition { get; } = new T();
    public override Fact Inspect(ICharacteristicInputs inputs) => new(value ? Answer.Yes : Answer.No, reason);
}
