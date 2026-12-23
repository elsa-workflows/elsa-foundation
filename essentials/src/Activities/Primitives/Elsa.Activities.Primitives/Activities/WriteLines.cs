extern alias ActivityContracts;

using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Registered = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Primitives.Activities;

/// <summary>
/// Writes multiple lines of text to the console. The multi-line counterpart of <see cref="WriteLine"/>:
/// each element of the <see cref="Lines"/> collection is written on its own line, preserving
/// console-parity with <see cref="WriteLine"/> (same <see cref="Console.WriteLine(string)"/> sink, no
/// <c>IStandardOutStreamProvider</c> indirection). A null/empty collection writes nothing.
/// </summary>
/// <remarks>
/// The runtime hydrates <see cref="Lines"/> from the invocation's committed input snapshot before
/// execution. The activity owns no argument wrapper or value address.
/// </remarks>
// ReplaySafe (#2581): as WriteLine, console lines from its materialized input and a constant transition.
// A crash before the next commit writes the lines again; no workflow state differs.
// The lines are written out of the workflow to the console, so a secret binding is refused there with that reason
// (the list type would refuse one too, with a less helpful message).
// ADR 0093 (spec 1230): meets C1-C10; C7/C8: a re-run writes the console lines again, no workflow state differs; synchronous.
[BackgroundExecutionSafe]
[RefusesSecretBinding(nameof(Lines), SecretBindingRefusalReason.EchoedToOutput)]
[Activity(TypeKey, Icon = "Terminal")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class WriteLines : Activity<ActivityUnit>, Registered.IActivity
{
    internal const string TypeKey = "Elsa.WriteLines";

    /// <summary>The lines to write. Each element is written on its own line in order.</summary>
    [ActivityInput(Key = nameof(Lines))]
    [Registered.ActivityInput(Key = nameof(Lines))]
    [JsonConverter(typeof(WriteLinesInputConverter))]
    public List<string>? Lines { get; set; }

    /// <summary>Writes each hydrated line in order, if any, and completes with a unit result.</summary>
    protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
    {
        Write();
        return ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
    }

    ValueTask<Registered.ActivityTransition> Registered.IActivity.ExecuteAsync(Registered.ActivityExecutionContext context)
    {
        Write();
        return ValueTask.FromResult(new Registered.ActivityTransition(Registered.ActivityTransitionKind.Complete,
            JsonSerializer.SerializeToElement(ActivityUnit.Value)));
    }

    private void Write()
    {
        if (Lines is null) return;
        foreach (var line in Lines)
            Console.WriteLine(line);
    }
}

internal sealed class WriteLinesInputConverter : JsonConverter<List<string>>
{
    public override List<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidLines();

        var lines = new List<string>(document.RootElement.GetArrayLength());
        foreach (var value in document.RootElement.EnumerateArray())
        {
            lines.Add(value.ValueKind switch
            {
                JsonValueKind.Null => "",
                JsonValueKind.String => value.GetString()!,
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
                _ => throw new InvalidLines()
            });
        }
        return lines;
    }

    public override void Write(Utf8JsonWriter writer, List<string> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var line in value)
            writer.WriteStringValue(line);
        writer.WriteEndArray();
    }

    private sealed class InvalidLines() : JsonException("WriteLines takes a list of strings, numbers or Booleans."), IRuntimeFaultClassification
    {
        public bool IsRetryable => false;
        public string FailureCode => "writelines.lines.invalid";
    }
}
