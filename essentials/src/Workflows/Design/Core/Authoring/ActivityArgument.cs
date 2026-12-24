using Elsa.Expressions.Core.Models;
using System.Reflection;

namespace Elsa.Workflows;

internal enum ActivityArgumentKind
{
    Omitted,
    Literal,
    Source,
    Default
}

/// <summary>What an activity method takes for an input: a fixed value, or a value that is read when the workflow runs.</summary>
public readonly struct ActivityArgument<T>
{
    private readonly bool _isExplicitNull;

    private ActivityArgument(
        ActivityArgumentKind kind,
        T? literal,
        WorkflowValue<T>? source,
        bool isExplicitNull = false)
    {
        Kind = kind;
        Literal = literal;
        Source = source;
        _isExplicitNull = isExplicitNull;
    }

    internal ActivityArgumentKind Kind { get; }
    internal T? Literal { get; }
    internal WorkflowValue<T>? Source { get; }

    public static ActivityArgument<T> Value(T? value) => new(ActivityArgumentKind.Literal, value, null);
    public static ActivityArgument<T> From(WorkflowValue<T> source) => new(ActivityArgumentKind.Source, default, source ?? throw new ArgumentNullException(nameof(source)));
    public static ActivityArgument<T> Null() => new(ActivityArgumentKind.Literal, default, null, isExplicitNull: true);
    public static ActivityArgument<T> Default() => new(ActivityArgumentKind.Default, default, null);

    public static implicit operator ActivityArgument<T>(T? value) => Value(value);
    public static implicit operator ActivityArgument<T>(WorkflowValue<T> source) => From(source);

    internal ArgumentValue Lower(string inputKey, MemberInfo? inputMember = null) => Kind switch
    {
        ActivityArgumentKind.Literal => ArgumentValue.FromClr(_isExplicitNull ? null : Literal, AuthoringExpressionTypes.Literal, typeof(T), inputMember),
        ActivityArgumentKind.Source => Source!.Lower(inputMember),
        ActivityArgumentKind.Default => ArgumentValue.FromClr(null, AuthoringExpressionTypes.Default),
        _ => throw new InvalidOperationException($"Input '{inputKey}' was omitted and cannot be lowered without its published contract default.")
    };
}

public static class ActivityArgument
{
    public static ActivityArgument<T> Value<T>(T? value) => ActivityArgument<T>.Value(value);
    public static ActivityArgument<T> From<T>(WorkflowValue<T> source) => ActivityArgument<T>.From(source);
    public static ActivityArgument<T> Null<T>() => ActivityArgument<T>.Null();
    public static ActivityArgument<T> Default<T>() => ActivityArgument<T>.Default();
}
