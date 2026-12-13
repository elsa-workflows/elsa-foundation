using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Decisions.Core;
using Elsa.Serialization.Core;
using Native = Kernel.Native;

namespace Elsa.Decisions.Workflows.Runtime.Activities;

/// <summary>The published Evaluate Decision contract. Actor Foundation executes it from the exact compiled executable.</summary>
// Preserve the previous declaring assembly's category in existing catalog hashes.
[Category("Runtime")]
[Activity("Elsa.EvaluateDecision", Icon = "TableProperties")]
[ActivityOutcome("Done")]
[ActivityOutcome("NoMatch")]
[ActivityOutcome("Refused")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
[RefusesSecretBinding(nameof(Decision), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(Inputs), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class EvaluateDecision(
    Native.IInvocationDecisionEvaluator? evaluator = null) : Activity<DecisionEvaluation>
{
    public const string ActivityType = "Elsa.EvaluateDecision";

    [ActivityInput(UIHint = "decision-version"), Required]
    public string Decision { get; set; } = string.Empty;

    [ActivityInput(DefaultValue = "{}", DefaultSyntax = "Object")]
    [JsonConverter(typeof(InputsJsonConverter))]
    public Dictionary<string, DecisionValue> Inputs { get; set; } = new(StringComparer.Ordinal);

    [ActivityInput(DefaultValue = "1000000", DefaultSyntax = "Literal")]
    public int OperationBudget { get; set; } = 1_000_000;

    protected override async ValueTask<ActivityTransition<DecisionEvaluation>> ExecuteAsync(ActivityExecutionContext context)
    {
        if (evaluator is null)
            return ActivityTransition.Fault<DecisionEvaluation>(new("decisions.authority-unavailable",
                "This decision requires an authenticated workflow start and an exact executable."));

        var input = Inputs is BoundInputs bound ? bound.Json : JsonSerializer.SerializeToNode(Inputs, JsonBaseline.Options);
        if (input is not (null or JsonObject))
            return ActivityTransition.Fault<DecisionEvaluation>(new("decisions.inputs-invalid", "Decision inputs must be an object."));
        var result = await evaluator.EvaluateAsync(Decision, (JsonObject?)input, OperationBudget, context.CancellationToken);
        if (result.Fault is { } fault)
            return ActivityTransition.Fault<DecisionEvaluation>(new(fault.Code, fault.Message, category: fault.Category, faultType: fault.FaultType));
        return result.Outcome == "Cancelled"
            ? ActivityTransition.Cancel<DecisionEvaluation>("Decision evaluation was cancelled.")
            : new DecisionCompletion(JsonSerializer.SerializeToElement(result.Value), OutcomeSelection.Named(result.Outcome));
    }

    // The evaluator supplies an already serialized result. Preserve its exact JSON, including an explicit null,
    // for the existing DecisionEvaluation projection.
    private sealed record DecisionCompletion(JsonElement Value, OutcomeSelection Selection)
        : ActivityTransition<DecisionEvaluation>, IActivityCompletionTransition
    {
        public override ActivityTransitionKind Kind => ActivityTransitionKind.Complete;
        object IActivityCompletionTransition.Result => Value;
        public Type ResultType => typeof(JsonElement);
    }

    // The existing authored input is a typed map. Retain the supplied JSON until the evaluator has checked
    // the current role and validated the original value, including any unknown keys.
    private sealed class BoundInputs(JsonNode? json) : Dictionary<string, DecisionValue>(StringComparer.Ordinal)
    {
        public JsonNode? Json { get; } = json;
    }

    private sealed class InputsJsonConverter : JsonConverter<Dictionary<string, DecisionValue>>
    {
        public InputsJsonConverter() { }

        public override bool HandleNull => true;

        public override Dictionary<string, DecisionValue> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var json = JsonNode.Parse(ref reader);
            var bound = new BoundInputs(json);
            if (json is not JsonObject) return bound;
            try
            {
                foreach (var (key, value) in json.Deserialize<Dictionary<string, DecisionValue>>(JsonBaseline.Options)!)
                    bound.Add(key, value);
            }
            catch (JsonException)
            {
                // Leave refusal to the authorized evaluator, which validates the preserved JSON.
            }

            return bound;
        }

        public override void Write(Utf8JsonWriter writer, Dictionary<string, DecisionValue> value, JsonSerializerOptions options)
        {
            if (value is BoundInputs bound)
                JsonSerializer.Serialize(writer, bound.Json, JsonBaseline.Options);
            else
                JsonSerializer.Serialize(writer, value, JsonBaseline.Options);
        }
    }
}
