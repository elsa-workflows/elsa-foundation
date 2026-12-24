using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Decisions.Core;
using Elsa.Decisions.Workflows.Actor;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Microsoft.Extensions.DependencyInjection;
using Contracts = Elsa.Activities;

namespace Elsa.Decisions.Workflows.Runtime.Activities;

/// <summary>The published Evaluate Decision contract. Actor Foundation executes it from the exact compiled executable.</summary>
// Preserve the previous declaring assembly's category in existing catalog hashes.
[Category("Runtime")]
[Activity(ActivityType, Icon = Icon)]
[ActivityOutcome("Done")]
[ActivityOutcome("NoMatch")]
[ActivityOutcome("Refused")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
[RefusesSecretBinding(nameof(Decision), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(Inputs), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class EvaluateDecision(
    ActorDecisionRunner? evaluator = null, Contracts.IActivityInvocationIdentity? identity = null) : Activity<DecisionEvaluation>
{
    public const string ActivityType = "Elsa.EvaluateDecision";
    private const string Icon = "TableProperties";
    private const string CancelledReason = "Decision evaluation was cancelled.";

    private Dictionary<string, DecisionValue> _inputs = new(StringComparer.Ordinal);

    [ActivityInput(UIHint = "decision-version"), Required]
    public string Decision { get; set; } = string.Empty;

    [ActivityInput(DefaultValue = "{}", DefaultSyntax = "Object")]
    [JsonConverter(typeof(InputsJsonConverter))]
    public Dictionary<string, DecisionValue> Inputs
    {
        get => _inputs is BoundInputs bound
            ? _inputs = bound.Json?.Deserialize<Dictionary<string, DecisionValue>>(JsonBaseline.Options) ?? new(StringComparer.Ordinal)
            : _inputs;
        set => _inputs = value;
    }

    [ActivityInput(DefaultValue = "1000000", DefaultSyntax = "Literal")]
    public int OperationBudget { get; set; } = 1_000_000;

    internal static Contracts.ActivityRegistration Register()
    {
        var type = typeof(EvaluateDecision);
        var decision = TypeReferenceFactory.FromClrType(typeof(string), TypeAliasConvention.CanonicalAlias);
        var inputs = TypeReferenceFactory.FromClrType(typeof(Dictionary<string, DecisionValue>), TypeAliasConvention.CanonicalAlias);
        var budget = TypeReferenceFactory.FromClrType(typeof(int), TypeAliasConvention.CanonicalAlias);
        var result = TypeReferenceFactory.FromClrType(typeof(DecisionEvaluation), TypeAliasConvention.CanonicalAlias);
        var descriptor = new Contracts.ActivityDescriptor(ActivityType, ActivityTypeMetadata.GetRegisteredVersion(type),
            Contracts.ActivityKind.Leaf,
            [
                new(nameof(Decision), decision.Alias, Required: true)
                {
                    CollectionKind = decision.CollectionKind.ToString(),
                    DisplayName = nameof(Decision),
                    UIHint = "decision-version",
                    SecretBindingRefusal = Contracts.SecretBindingRefusalReason.FixedAtPublish
                },
                new(nameof(Inputs), inputs.Alias, Required: false)
                {
                    CollectionKind = inputs.CollectionKind.ToString(),
                    DisplayName = nameof(Inputs),
                    DefaultValue = JsonSerializer.Deserialize<JsonElement>("{}"),
                    DefaultSyntax = "Object",
                    SecretBindingRefusal = Contracts.SecretBindingRefusalReason.EchoedToOutput
                },
                new(nameof(OperationBudget), budget.Alias, Required: false)
                {
                    CollectionKind = budget.CollectionKind.ToString(),
                    DisplayName = nameof(OperationBudget),
                    DefaultValue = JsonSerializer.SerializeToElement(1_000_000),
                    DefaultSyntax = "Literal"
                }
            ], [], ["Done", "NoMatch", "Refused"], [], Structure: null, IsTrigger: false,
            Contracts.SideEffectProfile.ReplaySafe, EffectFree: false, WaitsOnTimerOnly: false, Background: null,
            new Contracts.ActivityPresentation(nameof(EvaluateDecision), Icon: Icon))
        {
            Result = new Contracts.ActivityResultDescriptor(result.Alias, result.CollectionKind.ToString())
        };
        return new(type, descriptor, static scope => new RegisteredInvocation(ActivatorUtilities.CreateInstance<EvaluateDecision>(scope)),
            invocationType: typeof(RegisteredInvocation))
        {
            BeforeExecution = DecisionPreExecution.Registration,
            UsesInvocationIdentity = true
        };
    }

    protected override async ValueTask<ActivityTransition<DecisionEvaluation>> ExecuteAsync(ActivityExecutionContext context)
    {
        var result = await RunAsync(context.CancellationToken);
        if (result.Fault is { } fault)
            return ActivityTransition.Fault<DecisionEvaluation>(new(fault.Code, fault.Message, category: fault.Category, faultType: fault.FaultType));
        return result.Outcome == "Cancelled"
            ? ActivityTransition.Cancel<DecisionEvaluation>(CancelledReason)
            : new DecisionCompletion(JsonSerializer.SerializeToElement(result.Value), OutcomeSelection.Named(result.Outcome));
    }

    private async ValueTask<DecisionRunResult> RunAsync(CancellationToken cancellationToken)
    {
        if (evaluator is null || identity is null)
            return new("Refused", null, new("decisions.authority-unavailable",
                "This decision requires an authenticated workflow start and an exact executable."));

        // The workflow binder sets the input without reading the CLR view. The runner decodes typed values after authorization.
        var input = _inputs is BoundInputs bound ? bound.Json : JsonSerializer.SerializeToNode(_inputs, JsonBaseline.Options);
        if (input is not (null or JsonObject))
            return new("Refused", null, new("decisions.inputs-invalid", "Decision inputs must be an object."));
        return await evaluator.EvaluateAsync(identity, Decision, (JsonObject?)input, OperationBudget, cancellationToken);
    }

    // Keep the installed callback independent of the authored CLR descriptor and its pinned projection.
    internal sealed class RegisteredInvocation(EvaluateDecision activity) : Contracts.IActivity
    {
        [Contracts.ActivityInput]
        public string Decision { get => activity.Decision; set => activity.Decision = value; }

        [Contracts.ActivityInput, JsonConverter(typeof(InputsJsonConverter))]
        public Dictionary<string, DecisionValue> Inputs { get => activity.Inputs; set => activity.Inputs = value; }

        [Contracts.ActivityInput]
        public int OperationBudget { get => activity.OperationBudget; set => activity.OperationBudget = value; }

        public async ValueTask<Contracts.ActivityTransition> ExecuteAsync(Contracts.ActivityExecutionContext context)
        {
            var result = await activity.RunAsync(context.CancellationToken);
            if (result.Fault is { } fault)
                return new(Contracts.ActivityTransitionKind.Fault, Fault: fault);
            if (result.Outcome == "Cancelled")
                return new(Contracts.ActivityTransitionKind.Cancel, Outcome: "Cancelled", Fault: new("cancelled", CancelledReason));
            return new(Contracts.ActivityTransitionKind.Complete, JsonSerializer.SerializeToElement(result.Value), result.Outcome);
        }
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

        public override Dictionary<string, DecisionValue> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new BoundInputs(JsonNode.Parse(ref reader));

        public override void Write(Utf8JsonWriter writer, Dictionary<string, DecisionValue> value, JsonSerializerOptions options)
        {
            if (value is BoundInputs bound)
                JsonSerializer.Serialize(writer, bound.Json, JsonBaseline.Options);
            else
                JsonSerializer.Serialize(writer, value, JsonBaseline.Options);
        }
    }
}
