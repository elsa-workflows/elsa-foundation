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

public sealed record Fact(Answer Value, string Reason)
{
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
