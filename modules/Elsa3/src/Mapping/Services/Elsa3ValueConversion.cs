using System.Text.Json;
using Elsa.Primitives.Models;

namespace Elsa3.Mapping.Services;

/// <summary>
/// What Elsa 3 did with a script's result when a typed variable stored it (<c>Variable.Set</c>) or a typed input took it,
/// written as JavaScript around the script, because Elsa 4 uses the result as it is. The rules are those of spec 1228 research
/// R-5. A result Elsa 3 could not convert, or converts to a value a script cannot give exactly, fails the activity.
/// </summary>
internal static class Elsa3ValueConversion
{
    /// <summary>The largest integer a script holds exactly, 2^53 − 1.</summary>
    private const long MaxExactInteger = 9007199254740991;

    private const string IntegerText = @"/^\s*[+-]?\d+\s*$/";
    private const string NumberText = @"/^\s*[+-]?(\d+\.?\d*|\.\d+)(e[+-]?\d+)?\s*$/i";

    /// <summary>
    /// The converted script <paramref name="expression"/> with the conversion to <paramref name="type"/>, or null
    /// when there is none for that type. A script whose Elsa 3 source shows the right kind needs no conversion.
    /// </summary>
    public static string? Apply(string elsa3Source, string expression, TypeReference type, string target)
    {
        if (type.CollectionKind != CollectionKind.Single ||
            Elsa3ScriptResultKinds.ScalarTarget(type.Alias) is not { } scalar)
            return null;
        // A computed integer can be outside the variable's range, where Elsa 3 failed.
        var kind = Elsa3ScriptResultKinds.Infer(elsa3Source);
        if (Elsa3ScriptResultKinds.Fits(kind, scalar) && kind != Elsa3ScriptResultKind.Integer)
            return expression;

        return Convert(expression, type, target);
    }

    /// <summary>The converted script <paramref name="expression"/> with the conversion, or null when there is none for that type.</summary>
    public static string? Convert(string expression, TypeReference type, string target)
    {
        if (type.CollectionKind != CollectionKind.Single || Conversion(type.Alias) is not { } conversion)
            return null;

        var message = JsonSerializer.Serialize($"The value for {target} cannot be converted to {type.Alias}.");
        return $$"""
            (function (value) {
              // Elsa 3 converted the value to {{type.Alias}}.
              if (value === null || value === undefined) return null;
              const fail = () => { throw new TypeError({{message}}); };
              {{conversion}}
            })((
            {{expression}}
            ))
            """.ReplaceLineEndings("\n");
    }

    private static string? Conversion(string alias) => alias switch
    {
        "Boolean" => "return typeof value === 'object' ? fail() : typeof value !== 'string' ? value !== 0 && value !== false : /^\\s*(true|false)\\s*$/i.test(value) ? value.trim().toLowerCase() === 'true' : fail();",
        "String" => StringConversion,
        "Int32" => Integer(int.MinValue, int.MaxValue),
        "Int64" => Integer(-MaxExactInteger, MaxExactInteger),
        "Double" => Number + "\n  return Number.isFinite(number) ? number : fail();",
        "Decimal" => Number + "\n  if (!(Math.abs(number) < 7.9e28) || typeof value === 'string' && value.replace(/\\D/g, '').length > 15) fail();\n  return Number(number.toPrecision(15));",
        _ => null
    };

    private const string Number = $"const number = typeof value === 'object' || typeof value === 'string' && !{NumberText}.test(value) ? fail() : Number(value);";

    /// <summary>.NET writes other numbers with an exponent in its own form, and a date in the server's culture.</summary>
    private const string StringConversion = """
        if (typeof value === 'string') return value;
          if (typeof value === 'boolean') return value ? 'True' : 'False';
          if (typeof value === 'number') return value === 0 || Math.abs(value) >= 1e-4 && Math.abs(value) < 1e15 ? String(value) : fail();
          return value instanceof Date || ArrayBuffer.isView(value) ? fail() : JSON.stringify(value);
        """;

    /// <summary>.NET rounds a fraction to the nearest integer, and a half to the even one.</summary>
    private static string Integer(long min, long max) => $"""
        const number = typeof value === 'object' || typeof value === 'string' && !{IntegerText}.test(value) ? fail() : Number(value);
          const floor = Math.floor(number), rest = number - floor;
          const rounded = rest < 0.5 || rest === 0.5 && floor % 2 === 0 ? floor : floor + 1;
          return rounded >= {min} && rounded <= {max} ? rounded : fail();
        """;
}
