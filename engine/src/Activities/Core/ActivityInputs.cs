using System.Text.Json;
using Elsa.Primitives.Models;

namespace Elsa.Activities;

/// <summary>
/// The input values of one call of an activity that comes from an <see cref="IActivitySource"/>. The engine reads them by the
/// rules that hold for the properties of an activity class, as the types the descriptor declares. An activity that resumes
/// after a wait gets the values of its first call.
/// </summary>
public sealed class ActivityInputs
{
    private readonly ActivityDescriptor _activity;

    public ActivityInputs(ActivityDescriptor activity, IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(values);
        _activity = activity;
        Values = values;
    }

    /// <summary>The value of each input by its key. An input that the author left out, and that has no default, is not in it.</summary>
    public IReadOnlyDictionary<string, object?> Values { get; }

    /// <summary>
    /// Reads an input as the .NET type of its declared type, such as <see cref="string"/> for <c>String</c> and
    /// <see cref="JsonElement"/> for <c>Any</c>. An input without a value reads as null, so read an optional number as <c>int?</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The activity has no such input, or its value is no <typeparamref name="T"/>.</exception>
    public T? Get<T>(string key)
    {
        if (Values.GetValueOrDefault(key) is { } value)
            return value is T typed ? typed : throw Refused($"is {value.GetType().Name}, not {typeof(T).Name}");
        if (!_activity.Inputs.Any(input => input.Key == key))
            throw new InvalidOperationException($"{_activity.Type} has no input '{key}'.");
        return default(T) is null ? default : throw Refused($"has no value. Read it as {typeof(T).Name}?");

        InvalidOperationException Refused(string reason) => new($"{_activity.Type}'s input '{key}' {reason}.");
    }

    /// <summary>The .NET type of each input that a descriptor declares, or the refusal of one that needs a class.</summary>
    internal static IReadOnlyDictionary<string, Type> TypesOf(ActivityDescriptor activity)
    {
        var types = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var input in activity.Inputs)
        {
            if (input.RefusesItsSecret)
                throw new ArgumentException($"{activity.Type}'s credential input '{input.Key}' cannot accept a secret. It must be a String without a default.");
            var kind = input.CollectionKind is { } name ? Enum.Parse<CollectionKind>(name, ignoreCase: true) : CollectionKind.Single;
            if (FindType(input.Type) is not { } type)
                throw new ArgumentException($"{activity.Type}'s input '{input.Key}' has type '{input.Type}'. An activity without a class takes the built-in types and Any; write a class for another one.");
            if (!types.TryAdd(input.Key, TypeReferenceFactory.Close(type, new TypeReference(input.Type, kind, input.Element))))
                throw new ArgumentException($"{activity.Type} has more than one input with key '{input.Key}'.");
        }
        return types;
    }

    private static Type? FindType(string alias) =>
        alias == ConnectionAlias ? typeof(ConnectionReference) : TypeAliasConvention.FindBuiltInType(alias);

    private static readonly string ConnectionAlias = TypeAliasConvention.CanonicalAlias(typeof(ConnectionReference));
}
