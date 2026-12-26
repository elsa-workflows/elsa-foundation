using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities;
using Elsa.Decisions.Core;
using Elsa.Decisions.Workflows.Actor;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.Decisions.Workflows.Runtime.Activities;

/// <summary>Evaluates the exact published decision that the workflow was published with.</summary>
[Activity(ActivityType, Icon = "TableProperties"), Category("Decisions")]
[ActivityOutcome("Done")]
[ActivityOutcome("NoMatch")]
[ActivityOutcome("Refused")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
[RefusesSecretBinding(nameof(Decision), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(Inputs), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class EvaluateDecision(ActorDecisionRunner runner, IActivityInvocationIdentity identity) : Activity<DecisionEvaluation>
{
    public const string ActivityType = "Elsa.EvaluateDecision";

    [ActivityInput(UIHint = "decision-version"), Required]
    public string Decision { get; set; } = string.Empty;

    [ActivityInput(DefaultValue = "{}", DefaultSyntax = "Object")]
    [JsonConverter(typeof(DecisionInputsJsonConverter))]
    public Dictionary<string, DecisionValue> Inputs { get; set; } = new(StringComparer.Ordinal);

    [ActivityInput(DefaultValue = "1000000", DefaultSyntax = "Literal")]
    public int OperationBudget { get; set; } = 1_000_000;

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        var (evaluation, refusal) = await runner.EvaluateAsync(identity.Current, Decision, Inputs, OperationBudget, context.CancellationToken);
        if (evaluation is null)
            return Fault(refusal!.Code, refusal.Message);
        return evaluation.Status switch
        {
            "Success" => Complete(evaluation),
            "NoMatch" => Complete(evaluation, "NoMatch"),
            "Cancelled" => Cancel("Decision evaluation was cancelled."),
            _ => Complete(evaluation, "Refused")
        };
    }
}

/// <summary>Reads the typed decision values and refuses an undeclared key or a missing value. A null means no inputs.</summary>
internal sealed class DecisionInputsJsonConverter : JsonConverter<Dictionary<string, DecisionValue>>
{
    private static readonly JsonSerializerOptions Strict = new(JsonBaseline.Options)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };

    public override bool HandleNull => true;

    public override Dictionary<string, DecisionValue> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var json = JsonElement.ParseValue(ref reader);
        if (json.ValueKind == JsonValueKind.Null)
            return new(StringComparer.Ordinal);
        try
        {
            if (json.Deserialize<Dictionary<string, DecisionValue>>(Strict) is { } inputs && inputs.Values.All(value => value is not null))
                return inputs;
        }
        catch (JsonException) { }
        throw new DecisionInputsException();
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, DecisionValue> value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, Strict);
}

internal sealed class DecisionInputsException() : JsonException("Decision inputs must use the declared typed decision values."),
    IRuntimeFaultClassification
{
    public bool IsRetryable => false;
    public string FailureCode => "decisions.inputs-invalid";
}
