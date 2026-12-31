using System.Text.Json;
using Elsa.Decisions.Core;
using Elsa.Decisions.Persistence.Core;
using Elsa.Serialization.Core;

namespace Elsa.Decisions.Design;

internal static class DecisionCaseExpectation
{
    internal static void Validate(string status, JsonElement result)
    {
        switch (status)
        {
            case "Success" or "NoMatch":
                ValidateResult(result);
                break;
            case "InvalidInput" or "Unsupported" or "HitPolicyViolation" or "Unavailable":
                // Only errors can have an untagged null result.
                if (result.ValueKind != JsonValueKind.Null)
                    ValidateResult(result);
                break;
            default:
                throw Invalid("The expected decision status is unsupported.");
        }
    }

    internal static DecisionCaseComparison Compare(DecisionCase item, DecisionEvaluation evaluation)
    {
        var path = item.ExpectedStatus == evaluation.Status
            ? Difference(item.ExpectedResult, evaluation.Result, "$")
            : "$.status";

        return new DecisionCaseComparison(item.Id, item.Name, path is null, evaluation.Status, path,
            item.ExpectedResult.Clone(), evaluation.Result.Clone(),
            evaluation.Trace.Where(rule => rule.Matched).Select(rule => rule.RuleId).ToArray(),
            evaluation.Trace.Where(rule => rule.Selected).Select(rule => rule.RuleId).ToArray(),
            evaluation.Trace);
    }

    private static void ValidateResult(JsonElement result, int depth = 0)
    {
        if (depth > 32)
            throw Invalid("The expected result exceeds its supported depth.");
        if (result.ValueKind == JsonValueKind.Array)
        {
            if (result.GetArrayLength() > 1000)
                throw Invalid("The expected result exceeds its supported size.");
            foreach (var item in result.EnumerateArray())
                ValidateResult(item, depth + 1);
            return;
        }

        if (result.ValueKind != JsonValueKind.Object)
            throw Invalid("Expected results use exact tagged decision values.");

        if (ReadScalar(result) is { } scalar)
        {
            if (scalar.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)
                || NormalizeExpected(scalar.Kind, scalar.Value.GetString()) is null)
                throw Invalid("An expected scalar is malformed or unsupported.");
            return;
        }

        if (result.GetPropertyCount() > 16)
            throw Invalid("The expected row has too many outputs.");
        foreach (var output in result.EnumerateObject())
            ValidateResult(output.Value, depth + 1);
    }

    // A row can have columns named "kind" and "value". Its kind column holds another tagged value.
    private static (string Kind, JsonElement Value)? ReadScalar(JsonElement result)
    {
        if (result.GetPropertyCount() == 2 && result.TryGetProperty("kind", out var tag)
            && tag.ValueKind == JsonValueKind.String && result.TryGetProperty("value", out var value))
            return (tag.GetString()!, value);
        return null;
    }

    private static DecisionValue? NormalizeExpected(string kind, string? text)
    {
        if (kind == "number" && text is not null)
        {
            // Saved expectations allow an explicit plus but require a digit before the decimal point.
            var start = text.StartsWith('+') || text.StartsWith('-') ? 1 : 0;
            if (text.Length > 256 || text.Length == start || !char.IsAsciiDigit(text[start]))
                return null;
            if (text.StartsWith('+'))
                text = text[1..];
        }

        return new DecisionValue(kind, text).TryNormalize(out var scalar) ? scalar : null;
    }

    private static string? Difference(JsonElement expected, JsonElement actual, string path)
    {
        if (expected.ValueKind != actual.ValueKind)
            return path;

        switch (expected.ValueKind)
        {
            case JsonValueKind.Array:
                if (expected.GetArrayLength() != actual.GetArrayLength())
                    return path;

                var index = 0;
                foreach (var (left, right) in expected.EnumerateArray().Zip(actual.EnumerateArray()))
                {
                    var difference = Difference(left, right, $"{path}[{index}]");
                    if (difference is not null)
                        return difference;
                    index++;
                }
                return null;
            case JsonValueKind.Object:
                return ObjectDifference(expected, actual, path);
            default:
                return JsonCanonicalForm.Equals(expected, actual) ? null : path;
        }
    }

    private static string? ObjectDifference(JsonElement expected, JsonElement actual, string path)
    {
        if (ReadScalar(expected) is { Kind: "number" } left && ReadScalar(actual) is { Kind: "number" } right)
        {
            if (left.Value.ValueKind != JsonValueKind.String || right.Value.ValueKind != JsonValueKind.String)
                return path;
            var number = NormalizeExpected(left.Kind, left.Value.GetString());
            var answer = new DecisionValue(right.Kind, right.Value.GetString());
            return number is not null && answer.TryNormalize(out var normalized) && number == normalized ? null : path;
        }

        var expectedOutputs = expected.EnumerateObject().OrderBy(output => output.Name, StringComparer.Ordinal).ToArray();
        var actualOutputs = actual.EnumerateObject().OrderBy(output => output.Name, StringComparer.Ordinal).ToArray();
        if (!expectedOutputs.Select(output => output.Name).SequenceEqual(actualOutputs.Select(output => output.Name)))
            return path;

        for (var index = 0; index < expectedOutputs.Length; index++)
        {
            var output = expectedOutputs[index];
            var difference = Difference(output.Value, actualOutputs[index].Value, $"{path}.{output.Name}");
            if (difference is not null)
                return difference;
        }
        return null;
    }

    private static DecisionDesignException Invalid(string message) => new("invalid", message);
}
