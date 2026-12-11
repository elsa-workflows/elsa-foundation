using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>
/// RunJavaScript's engine on the kernel host: the isolated Jint evaluator, with its time, statement and recursion
/// limits. The program sees its arguments as <c>args</c>, a writable local copy (spec 1228). Its result comes back with
/// each number's JSON text kept, and its outcome selection on its own channel: only a returned
/// <c>complete(result, outcomes)</c> selects (spec 1208 FR-007). Given the step's workflow state (spec 1264), it also sees
/// <c>variables</c>, <c>getVariable</c>, <c>setVariable</c> and, where its node declares it, <c>workflowState</c>; their
/// writes go to the step state, which the engine applies with the step's commit.
/// </summary>
public sealed class JintNativeScripts(IJavaScriptScriptEvaluator evaluator) : INativeScripts
{
    /// <inheritdoc />
    public ValueTask<NativeScriptResult> EvaluateAsync(string script, JsonObject arguments, bool undefinedAsNull, CancellationToken cancellationToken) =>
        EvaluateAsync(script, arguments, undefinedAsNull, null, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<NativeScriptResult> EvaluateAsync(string script, JsonObject arguments, bool undefinedAsNull, INativeStepState? state,
        CancellationToken cancellationToken)
    {
        var variables = state is null ? null : new KernelScriptVariables(state);
        var workflowState = state is null ? null : new KernelScriptWorkflowState(state);
        JavaScriptScriptEvaluationResult result;
        try
        {
            result = await evaluator.EvaluateAsync(new JavaScriptScriptEvaluationRequest(script, JsonSerializer.SerializeToElement(arguments), cancellationToken)
            {
                UndefinedAsNull = undefinedAsNull,
                Variables = variables,
                WorkflowState = workflowState
            });
        }
        // A refused read is the step's fault, also when the script caught it and then failed another way, its
        // completion included.
        catch (Exception) when (variables?.Refusal is { } refused && !cancellationToken.IsCancellationRequested)
        {
            throw new NativeScriptCompletionException(INativeStepState.RefusedCode, refused);
        }
        catch (JavaScriptCompletionException invalid)
        {
            throw new NativeScriptCompletionException(invalid.Code, invalid.Message);
        }
        // A refused read faults the step even when the script caught the error it raised (spec 1222 FR-017a).
        if (variables?.Refusal is { } refusal) throw new NativeScriptCompletionException(INativeStepState.RefusedCode, refusal);
        var value = result.Value is { } element ? JsonNode.Parse(element.GetRawText()) : null;
        // A returned null parses to no node, as undefined does; Returned keeps them apart.
        var returned = result.Value is not null;
        return result.SelectionState switch
        {
            JavaScriptOutcomeSelectionState.Named => new NativeScriptResult(value, NativeScriptSelection.Named, result.OutcomeNames) { Returned = returned },
            JavaScriptOutcomeSelectionState.Empty => new NativeScriptResult(value, NativeScriptSelection.Empty) { Returned = returned },
            _ => new NativeScriptResult(value) { Returned = returned },
        };
    }
}

/// <summary>
/// A script step's variables (spec 1264) as the JavaScript evaluator reads and writes them: each read and each write goes
/// to the engine's step state. A refused read is kept here, so the step faults even if the script catches the error.
/// </summary>
/// <remarks>Interim piece of ADR 0101 slice 3 (#6779).</remarks>
internal sealed class KernelScriptVariables(INativeStepState state) : IScriptVariableSession
{
    private static readonly JsonElement Null = JsonSerializer.SerializeToElement<object?>(null);

    public IReadOnlyList<string> CandidateNames => state.VariableNames;

    /// <summary>The first refused read, naming the variable and never a value; null when none was refused.</summary>
    public string? Refusal { get; private set; }

    /// <summary>The kernel serves no protected values to a script: a protected variable is not mapped.</summary>
    public bool HasReadProtectedValue => false;

    public ExpressionVariableRead Read(string name)
    {
        var read = state.ReadVariable(name);
        if (read.Refusal is { } refusal)
        {
            Refusal ??= refusal;
            return ExpressionVariableRead.Refused(refusal);
        }
        if (!read.Found) return ExpressionVariableRead.Missing;
        return ExpressionVariableRead.Present(read.Value is null ? Null : JsonSerializer.SerializeToElement(read.Value));
    }

    // The evaluator applies writes after the script has run (JavaScriptValueWrites), so a script never catches a write
    // refusal: it faults the step as it is thrown.
    public void Write(string name, JsonElement? value) => state.WriteVariable(name, Node(value));

    public bool IsReadOnly(string name) => state.IsReadOnly(name);

    internal static JsonNode? Node(JsonElement? value) =>
        value is not { } element || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : JsonNode.Parse(element.GetRawText());
}

/// <summary>
/// A script step's <c>workflowState</c> (spec 1264): outputs, correlation id and instance name, kept by the engine's step
/// state and applied with the step's commit. A refusal is sticky, so a script that catches it still faults.
/// </summary>
/// <remarks>Interim piece of ADR 0101 slice 3 (#6779).</remarks>
internal sealed class KernelScriptWorkflowState(INativeStepState state) : IScriptWorkflowState
{
    private Exception? _refusal;

    public bool TryGetOutput(string name, out JsonElement value)
    {
        value = default;
        bool found;
        JsonNode? node;
        try { found = state.TryGetOutput(name, out node); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        { _refusal ??= exception; throw; }
        if (!found) return false;
        value = JsonSerializer.SerializeToElement(node);
        return true;
    }

    public void SetOutput(string name, JsonElement value) => Run(() => state.SetOutput(name, KernelScriptVariables.Node(value)));

    public string? CorrelationId
    {
        get => Get(() => state.CorrelationId);
        set => Run(() => state.CorrelationId = value);
    }

    public string? InstanceName
    {
        get => Get(() => state.InstanceName);
        set => Run(() => state.InstanceName = value);
    }

    public bool HasReadProtectedValue => false;

    public void Refuse(string code, string reason)
    {
        _refusal ??= new NativeScriptCompletionException(code, $"{code}: {reason}");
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
