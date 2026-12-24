extern alias ActivityContracts;

using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Registered = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Scripting.Activities;

/// <summary>Runs a registered script over the capabilities granted to this invocation.</summary>
internal sealed class RegisteredScriptInvocation(IJavaScriptScriptEvaluator evaluator, Registered.IActivityExecutionSettings settings,
    Registered.IActivityVariables? variables = null, Registered.IActivityWorkflowState? workflowState = null,
    IExecutionWarningSink? warnings = null) : Registered.IActivity
{
    private static readonly Lazy<ObjectFactory<RegisteredScriptInvocation>> Factory =
        new(() => ActivatorUtilities.CreateFactory<RegisteredScriptInvocation>(Type.EmptyTypes));

    internal static RegisteredScriptInvocation Create(IServiceProvider scope) => Factory.Value(scope, null);

    private const string VariableRefusedCode = "javascript.variable.refused";
    private static readonly JsonSerializerOptions ResultJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    [Registered.ActivityInput(Key = "script")]
    [JsonConverter(typeof(RegisteredScriptTextConverter))]
    public string Script { get; set; } = "";

    [Registered.ActivityInput(Key = "arguments")]
    [JsonConverter(typeof(RegisteredScriptArgumentsConverter))]
    public JsonElement Arguments { get; set; }

    [Registered.ActivityInput(Key = RunJavaScript.PossibleOutcomesInputKey)]
    [JsonConverter(typeof(RegisteredScriptOutcomesConverter))]
    public ICollection<string>? PossibleOutcomes { get; set; }

    public async ValueTask<Registered.ActivityTransition> ExecuteAsync(Registered.ActivityExecutionContext context)
    {
        if (string.IsNullOrWhiteSpace(Script)) return Complete(null);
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
                UndefinedAsNull = settings.UndefinedAsNull,
                Variables = session,
                WorkflowState = state,
                Warnings = warnings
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
        if (evaluated.SelectionState == JavaScriptOutcomeSelectionState.Unspecified) return Complete(evaluated.Value);
        if (evaluated.SelectionState == JavaScriptOutcomeSelectionState.Empty) return Complete(evaluated.Value, []);
        foreach (var name in evaluated.OutcomeNames)
            if (!(name == "Done" || PossibleOutcomes?.Contains(name) == true))
                return Fault(JavaScriptCompletionException.FaultCode, $"The script selected outcome '{name}', which is not Done or one of this node's possible outcomes.");
        if (evaluated.OutcomeNames.Count > 1 && evaluated.OutcomeNames.Contains("Done"))
            return Fault(JavaScriptCompletionException.FaultCode, $"The script selected Done together with other outcomes ({string.Join(", ", evaluated.OutcomeNames)}); Done stands alone.");
        return Complete(evaluated.Value, evaluated.OutcomeNames);
    }

    private static Registered.ActivityTransition Complete(JsonElement? value, IReadOnlyList<string>? outcomes = null)
    {
        var result = JsonSerializer.SerializeToElement(new RunJavaScriptResult(value), ResultJson);
        return new(Registered.ActivityTransitionKind.Complete, result) { Outcomes = outcomes };
    }

    private static Registered.ActivityTransition Fault(string code, string message) =>
        new(Registered.ActivityTransitionKind.Fault, Fault: new Registered.ActivityFault(code, message));

    private sealed class InvocationScriptVariables(Registered.IActivityVariables variables) : IScriptVariableSession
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

    private sealed class InvocationScriptWorkflowState(Registered.IActivityWorkflowState? state) : IScriptWorkflowState
    {
        private Exception? _refusal;
        private Registered.IActivityWorkflowState Current => state ??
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
