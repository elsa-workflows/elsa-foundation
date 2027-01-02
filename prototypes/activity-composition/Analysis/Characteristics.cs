using System.Reflection;

namespace Innovation.ActivityComposition;

public enum Aggregation { Any, All }
public enum Answer { Unknown, No, Yes }

public abstract record Characteristic<TValue>(string Key, string DisplayName, string Description);

public abstract record BooleanCharacteristic(
    string Key, string DisplayName, string Description, Aggregation Aggregation)
    : Characteristic<bool>(Key, DisplayName, Description)
{
    internal Answer Decisive => Aggregation == Aggregation.Any ? Answer.Yes : Answer.No;

    internal Answer Combine(IEnumerable<Answer> values)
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

public sealed record ActivityContract(string TypeKey, string Version);
public sealed record Fact(Answer Value, string Reason)
{
    public Answer Value { get; } = Enum.IsDefined(Value) ? Value : throw new ArgumentOutOfRangeException(nameof(Value));
}

/// <summary>Both attribute and fluent declarations become the same typed rule.</summary>
public abstract class CharacteristicDeclarationAttribute : Attribute
{
    internal abstract void AddTo(Declarations declarations, ActivityContract activity);
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class CharacteristicAttribute<T>(bool value, string reason) : CharacteristicDeclarationAttribute
    where T : BooleanCharacteristic, new()
{
    internal override void AddTo(Declarations declarations, ActivityContract activity) =>
        declarations.For<T>(activity, value, reason);
}

/// <summary>Packages supply facts. The composing host assigns their provenance and authority.</summary>
public sealed class Declarations
{
    internal Dictionary<(ActivityContract Activity, Type Definition), Func<Occurrence, Fact>> Rules { get; } = [];

    public Declarations FromAttributes<TActivity>(ActivityContract activity)
    {
        foreach (var attribute in typeof(TActivity).GetCustomAttributes<CharacteristicDeclarationAttribute>(inherit: false))
            attribute.AddTo(this, activity);
        return this;
    }

    public Declarations For<T>(ActivityContract activity, bool value, string reason)
        where T : BooleanCharacteristic, new() =>
        For<T>(activity, _ => new Fact(value ? Answer.Yes : Answer.No, reason));

    public Declarations For<T>(ActivityContract activity, Func<Occurrence, Fact> inspect)
        where T : BooleanCharacteristic, new()
    {
        ArgumentNullException.ThrowIfNull(inspect);
        Rules.Add((activity, typeof(T)), inspect);
        return this;
    }
}
