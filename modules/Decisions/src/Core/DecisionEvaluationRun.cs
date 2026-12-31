using System.Text;
using System.Text.Json;
using System.Xml;
using Elsa.Serialization.Core;

namespace Elsa.Decisions.Core;

// Only one invocation owns the trace and budget. A scoped engine can serve concurrent callers.
internal sealed class DecisionEvaluationRun(DecisionArtifact artifact, int operationBudget, CancellationToken cancellationToken)
{
    private const int MaximumInputPayloadBytes = 262_144;
    private readonly List<DecisionRuleTrace> _traces = [];
    private int _operations;

    internal DecisionEvaluation Evaluate(IReadOnlyDictionary<string, DecisionValue> inputs)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (artifact is null || inputs is null)
                return Result("InvalidInput", code: "InvalidInvocation");
            if (artifact.ProfileId != DecisionXml.Profile || artifact.SemanticsId != DecisionXml.Semantics)
                return Result("Unavailable", code: "UnsupportedSemantics");

            var table = ReadVerifiedTable();
            if (table is null)
                return Result("Unsupported", code: "InvalidArtifact");

            var error = NormalizeInputs(table, inputs, out var values);
            if (error is not null)
                return Result("InvalidInput", code: error);

            var matches = MatchRows(table, values);
            return ApplyHitPolicy(table, matches);
        }
        catch (OperationCanceledException)
        {
            return Result("Cancelled", code: "Cancelled");
        }
        catch (EvaluationBudgetException)
        {
            return Result("BudgetExceeded", code: "BudgetExceeded");
        }
        catch (DecisionLanguageException exception)
        {
            return Result("InvalidInput", code: exception.Code);
        }
        catch (Exception exception) when (exception is XmlException or DecoderFallbackException)
        {
            return Result("Unsupported", code: "InvalidArtifact");
        }
    }

    private DecisionTable? ReadVerifiedTable()
    {
        var bytes = artifact.ExecutableBytes;
        if (bytes.Length > DecisionXml.MaximumXmlBytes || !ValidHash(artifact.ContentHash) ||
            !ValidHash(artifact.SourceHash) || DecisionXml.Hash(bytes) != artifact.ContentHash)
            return null;

        var table = new DecisionXml(cancellationToken).Parse(DecisionXml.Decode(bytes));
        if (table is null || table.Id != artifact.DecisionId)
            return null;

        return DecisionXml.Canonical(table, cancellationToken).AsSpan().SequenceEqual(bytes) ? table : null;
    }

    private static bool ValidHash(string? hash) =>
        hash?.Length == 64 && hash.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private string? NormalizeInputs(
        DecisionTable table,
        IReadOnlyDictionary<string, DecisionValue> inputs,
        out Dictionary<string, DecisionValue> values)
    {
        values = new(StringComparer.Ordinal);
        if (inputs.Count > table.Inputs.Length)
            return "InputMembership";

        foreach (var (name, value) in inputs)
        {
            Tick();
            if (values.Count >= DecisionXml.MaximumInputs || name is null || !values.TryAdd(name, DecisionScalars.Normalize(value)))
                return "InputMembership";
        }

        if (JsonSerializer.SerializeToUtf8Bytes(values, JsonBaseline.Options).Length > MaximumInputPayloadBytes)
            return "InputPayloadTooLarge";

        foreach (var input in table.Inputs)
        {
            if (!values.TryGetValue(input.Name, out var value))
                return "MissingInput";
            if (value.Kind != "null" && value.Kind != input.Type)
                return "InputTypeMismatch";
        }

        return null;
    }

    private List<int> MatchRows(DecisionTable table, Dictionary<string, DecisionValue> values)
    {
        var matches = new List<int>();
        // FIRST still reports subsequent matches. Every completed row contributes one trace.
        foreach (var row in table.Rows)
        {
            Tick();
            var cells = new DecisionCellTrace[table.Inputs.Length];
            var matched = true;
            for (var index = 0; index < table.Inputs.Length; index++)
            {
                Tick();
                var input = table.Inputs[index];
                var truth = MatchCell(row.Tests[index], values[input.Name]);
                cells[index] = new(input.Id, truth switch { true => "true", false => "false", null => "unknown" });
                matched &= truth == true;
            }

            if (matched)
                matches.Add(_traces.Count);
            _traces.Add(new(row.Id, matched, false, cells));
        }

        return matches;
    }

    private bool? MatchCell(UnaryTest test, DecisionValue input)
    {
        if (test.Wildcard)
            return input.Kind != "null";

        // Nullable OR preserves unknown unless an alternative matches. Charge every alternative.
        bool? matched = false;
        foreach (var alternative in test.Alternatives)
        {
            Tick();
            matched |= alternative.Match(input);
        }

        return test.Negated ? !matched : matched;
    }

    private DecisionEvaluation ApplyHitPolicy(DecisionTable table, List<int> matches)
    {
        if (matches.Count == 0)
            return Result("NoMatch", Tagged(new DecisionValue("null", null)));
        if (table.Policy == "UNIQUE" && matches.Count > 1)
            return Result("HitPolicyViolation", code: "UniqueOverlap");
        if (table.Policy == "ANY" && !OutputsAgree(table, matches))
            return Result("HitPolicyViolation", code: "AnyConflict");

        var outputs = new List<JsonElement>();
        foreach (var index in matches)
        {
            Tick();
            var trace = _traces[index];
            _traces[index] = new(trace.RuleId, trace.Matched, true, trace.Cells);
            // ANY selects every matching rule but emits its common value only once.
            if (table.Policy == "ANY" && outputs.Count > 0)
                continue;

            outputs.Add(WriteOutput(table.Outputs, table.Rows[index].Values));
            if (table.Policy is "FIRST" or "UNIQUE")
                break;
        }

        var result = table.Policy is "RULE ORDER" or "COLLECT"
            ? JsonSerializer.SerializeToElement(outputs, JsonBaseline.Options)
            : outputs[0];
        return Result("Success", result);
    }

    private bool OutputsAgree(DecisionTable table, List<int> matches)
    {
        var first = table.Rows[matches[0]].Values;
        foreach (var index in matches.Skip(1))
        {
            var values = table.Rows[index].Values;
            for (var column = 0; column < table.Outputs.Length; column++)
            {
                Tick();
                if (!DecisionScalars.Equal(first[column], values[column]))
                    return false;
            }
        }

        return true;
    }

    private JsonElement WriteOutput(DecisionOutput[] outputs, DecisionValue[] values)
    {
        foreach (var _ in outputs)
            Tick();

        if (outputs.Length == 1)
            return Tagged(values[0]);

        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        for (var column = 0; column < outputs.Length; column++)
            fields.Add(outputs[column].Name, Tagged(values[column]));
        return JsonSerializer.SerializeToElement(fields, JsonBaseline.Options);
    }

    private static JsonElement Tagged(DecisionValue value) => JsonSerializer.SerializeToElement(value, JsonBaseline.Options);

    private void Tick()
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_operations >= operationBudget)
            throw new EvaluationBudgetException();
        _operations++;
    }

    private DecisionEvaluation Result(string status, JsonElement value = default, string? code = null) =>
        new(status, artifact?.DecisionId ?? "", artifact?.ContentHash ?? "", artifact?.ProfileId ?? "",
            artifact?.SemanticsId ?? "", value, _traces,
            code is null ? [] : [new DecisionDiagnostic(code, "Decision evaluation did not produce a successful result.", artifact?.DecisionId)],
            _operations);

    private sealed class EvaluationBudgetException : Exception;
}
