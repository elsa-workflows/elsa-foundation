using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.JavaScript.Core.Contracts;

namespace Elsa.Activities.Scripting.Activities;

/// <summary>
/// Executes a stateful JavaScript program from explicit pinned inputs and returns one typed result.
/// </summary>
/// <remarks>
/// <para>
/// The script receives <c>args</c>, plain JavaScript values built from JSON; changing them is local to the run
/// (spec 1228). It reads and writes workflow variables through <c>variables</c> (<c>variables.order</c>,
/// <c>variables['order']</c>), <c>getVariable(name)</c> and <c>setVariable(name, value)</c>, over the step's variable
/// session (spec 1222 FR-033, spec 1231, ADR 0090):
/// a read returns the committed value plus the step's own changes and is recorded; a change it makes, by assigning the
/// variable or a member of a value it read, is written with the step, and a change made without assigning the
/// variable is written too, with a warning (ADR 0090 C2). The body also receives the bounded
/// <c>workflowState</c> capability for explicit workflow output and identity assignments (spec 1234). It cannot reach
/// services, configuration or the ambient activity context.
/// </para>
/// <para>
/// <c>workflowState.getOutput/setOutput</c>, <c>getCorrelationId/setCorrelationId</c> and
/// <c>getInstanceName/setInstanceName</c> read pending state and stage changes in this evaluation's checkpoint.
/// Output reads are JSON copies; setters return undefined. Faults, cancellation and caught host refusals discard the
/// evaluation's successful effects. Existing waits retain their captured correlation keys. This capability is unavailable
/// to input expressions, background workers and closed reusable graph bodies.
/// </para>
/// <para>
/// Constructor parameters are services; workflow data is hydrated into the ordinary properties below before
/// execution. The evaluator applies its configured timeout, statement, recursion, and cancellation limits.
/// </para>
/// <para>
/// <b>Outcomes (ADR 0045 §6, spec 1208).</b> The script selects outcomes only by returning the value of the built-in
/// pure constructor <c>complete(result, outcomes)</c>: <c>return complete(order, 'Approved')</c> selects one outcome,
/// <c>return complete(order, ['Approved', 'Audit'])</c> several, <c>return complete(order, [])</c> none, and
/// <c>return complete(order)</c> or any ordinary returned value completes with <c>Done</c>. A returned value is the
/// activity's result only and never selects an outcome, so returning data cannot change the route (#1114 routed by
/// return value; that is gone, and so is its <c>Unmatched</c> outcome).
/// </para>
/// <para>
/// Authoring <see cref="PossibleOutcomes"/> declares the node's outcome set: <c>Done</c> plus each listed name, pinned
/// at publication. A completion may select several of them. A selected name outside the set, or an invalid
/// <c>complete</c> value, faults the step with <c>VF-ACT-006</c>. The selection takes effect only when the script
/// completes successfully; a fault discards it.
/// </para>
/// </remarks>
// Deliberately not [Background] (ADR 0093 C9, spec 1230): a script reads variables by name (ADR 0089) and writes them
// (ADR 0090 decision 3), and a background worker has no access to variables. Marking it needs that access first.
[DisplayName("Run JavaScript")]
[ActivityValueOutcomes(RunJavaScript.PossibleOutcomesInputKey, UnmatchedOutcome = null, SelectsOnEveryCompletion = false)]
[ActivityScriptOutcomes("script")]
[Activity(ActivityType)]
public sealed class RunJavaScript(IJavaScriptScriptEvaluator evaluator, IActivityExecutionSettings settings,
    IExecutionWarningSink warnings, IActivityVariables? variables = null, IActivityWorkflowState? workflowState = null) : Activity<RunJavaScriptResult>
{
    /// <summary>
    /// The contract key of <see cref="PossibleOutcomes"/>. <c>ActivityValueOutcomes</c> resolves its source by
    /// contract key (that is how the publish compiler looks up the authored binding), not by property name, so the
    /// two must be spelled from the same constant.
    /// </summary>
    public const string PossibleOutcomesInputKey = "possibleOutcomes";

    /// <summary>The stable activity type key.</summary>
    public const string ActivityType = "Elsa.RunJavaScript";

    private const string VariableRefusedCode = "javascript.variable.refused";

    /// <summary>The JavaScript program to execute.</summary>
    [ActivityInput(Key = "script", UIHint = ActivityInputUIHints.MultiLine)]
    [JsonConverter(typeof(ScriptTextConverter))]
    [Required]
    public string Script { get; set; } = "";

    /// <summary>The complete explicit argument object exposed to the program as read-only <c>args</c>.</summary>
    [ActivityInput(Key = "arguments", DefaultValue = "{}")]
    [JsonConverter(typeof(ScriptArgumentsConverter))]
    public JsonElement Arguments { get; set; }

    /// <summary>
    /// The outcome names the script may select with <c>complete(result, outcomes)</c>. Each authored name becomes an
    /// outcome port on this node, next to <c>Done</c>.
    /// </summary>
    [ActivityInput(Key = PossibleOutcomesInputKey)]
    [JsonConverter(typeof(ScriptOutcomesConverter))]
    public ICollection<string>? PossibleOutcomes { get; set; }

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        if (string.IsNullOrWhiteSpace(Script)) return Completed(null);
        if (Arguments.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))
            return Fault("javascript.arguments.invalid", "RunJavaScript's arguments must be an object.");

        var session = variables is null ? null : new InvocationScriptVariables(variables);
        var state = workflowState is null && variables is null ? null : new InvocationScriptWorkflowState(workflowState);
        JavaScriptScriptEvaluationResult evaluated;
        try
        {
            var arguments = Arguments.ValueKind == JsonValueKind.Object ? Arguments : JsonSerializer.SerializeToElement(new { });
            evaluated = await evaluator.EvaluateAsync(new(Script, arguments, context.CancellationToken)
            {
                Warnings = warnings,
                UndefinedAsNull = settings.UndefinedAsNull,
                Variables = session,
                WorkflowState = state
            });
        }
        catch (Exception) when (context.CancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) when (session?.Refusal is { } refusal) { return Fault(VariableRefusedCode, refusal); }
        catch (JavaScriptCompletionException invalid) { return Fault(invalid.Code, invalid.Message); }
        catch (InvocationStateRefusal refusal) { return Fault(refusal.Code, refusal.Message); }
        catch (Exception error)
        {
            var message = error.GetType().Name + ": " + error.Message;
            return Fault("javascript.failed", message[..Math.Min(message.Length, 2048)]);
        }

        if (session?.Refusal is { } refused) return Fault(VariableRefusedCode, refused);
        if (evaluated.SelectionState == JavaScriptOutcomeSelectionState.Unspecified) return Completed(evaluated.Value);
        if (evaluated.SelectionState == JavaScriptOutcomeSelectionState.Empty) return Completed(evaluated.Value, []);
        foreach (var name in evaluated.OutcomeNames)
            if (!(name == "Done" || PossibleOutcomes?.Contains(name) == true))
                return Fault(JavaScriptCompletionException.FaultCode, $"The script selected outcome '{name}', which is not Done or one of this node's possible outcomes.");
        if (evaluated.OutcomeNames.Count > 1 && evaluated.OutcomeNames.Contains("Done"))
            return Fault(JavaScriptCompletionException.FaultCode, $"The script selected Done together with other outcomes ({string.Join(", ", evaluated.OutcomeNames)}); Done stands alone.");
        return Completed(evaluated.Value, evaluated.OutcomeNames);
    }

    private static ActivityTransition Completed(JsonElement? value, IReadOnlyList<string>? outcomes = null) =>
        Complete(new RunJavaScriptResult(value)) with { Outcomes = outcomes };

    private sealed class InvocationScriptVariables(IActivityVariables variables) : IScriptVariableSession
    {
        private static readonly JsonElement Null = JsonSerializer.SerializeToElement<object?>(null);

        public IReadOnlyList<string> CandidateNames => variables.Names;
        public string? Refusal { get; private set; }
        public bool HasReadProtectedValue => false;

        public ExpressionVariableRead Read(string name)
        {
            var read = variables.Read(name);
            if (read.Refusal is { } refusal)
            {
                Refusal ??= refusal;
                return ExpressionVariableRead.Refused(refusal);
            }
            return read.Found ? ExpressionVariableRead.Present(read.Value) : ExpressionVariableRead.Missing;
        }

        public void Write(string name, JsonElement? value) => variables.Write(name, value ?? Null);
        public bool IsReadOnly(string name) => variables.IsReadOnly(name);
    }

    private sealed class InvocationScriptWorkflowState(IActivityWorkflowState? state) : IScriptWorkflowState
    {
        private Exception? _refusal;
        private IActivityWorkflowState Current => state ??
            throw new InvocationStateRefusal(VariableRefusedCode, "This script's node does not declare workflow state access.");

        public bool TryGetOutput(string name, out JsonElement value)
        {
            try { return Current.TryGetOutput(name, out value); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            { _refusal ??= exception; throw; }
        }

        public void SetOutput(string name, JsonElement value) => Run(() => Current.SetOutput(name, value));

        public string? CorrelationId
        {
            get => Get(() => Current.CorrelationId);
            set => Run(() => Current.CorrelationId = value);
        }

        public string? InstanceName
        {
            get => Get(() => Current.InstanceName);
            set => Run(() => Current.InstanceName = value);
        }

        public bool HasReadProtectedValue => false;

        public void Refuse(string code, string reason)
        {
            _refusal ??= new InvocationStateRefusal(code, $"{code}: {reason}");
            throw _refusal;
        }

        public void ThrowIfRefused()
        {
            if (_refusal is { } refusal) throw refusal;
        }

        private string? Get(Func<string?> read)
        {
            try { return read(); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            { _refusal ??= exception; throw; }
        }

        private void Run(Action action)
        {
            try { action(); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            { _refusal ??= exception; throw; }
        }
    }

    private sealed class InvocationStateRefusal(string code, string message) : InvalidOperationException(message)
    {
        public string Code { get; } = code;
    }
}

/// <summary>The atomic, persistable result returned by a JavaScript activity.</summary>
public sealed record RunJavaScriptResult
{
    public RunJavaScriptResult(JsonElement? value) => Value = value?.Clone();

    [Output(Key = "result", Path = "value", IsRequired = false)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Value { get; }
}
