using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Services;
using Kernel.Native;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>
/// Host-evaluated expressions on the kernel host (owner decision of 25 November): each one runs on the shell's
/// <see cref="IPortableExpressionEvaluator"/>, which applies the binding-readonly-v1 profile (spec 1223) and normalizes the result by its type,
/// in one service scope a turn opens the first time it evaluates one. The resolved parameters become the definition's
/// parameters. A variable read that publishing pinned arrives as a parameter keyed <c>variables.&lt;name&gt;</c>
/// (spec 1222 FR-003) and stays under the variables root, for JavaScript and for Liquid.
/// An expression publication marked with a computed or opaque variable read also gets a lookup over the variables it
/// may read (spec 1222 FR-008); a name that matches none is reported to <paramref name="warnings"/> as VF-READ-001.
/// An evaluation that does not complete synchronously faults, since a turn evaluates bindings synchronously. A shell that is
/// not active, or that is going away, makes the evaluator unavailable: the turn rolls back and keeps its messages, so
/// Recover runs it again without first committing a failed expression result.
/// Release 1's kernel runs on the default shell only, and host expressions use that shell's JavaScript limits.
/// </summary>
public sealed class PortableNativeExpressions(Func<(IServiceProvider Services, IAsyncDisposable Lifetime)> open, IExecutionWarningSink? warnings = null) : INativeExpressions
{
    private readonly Lazy<Task<IReadOnlySet<string>>> _languages = new(() => ReadLanguagesAsync(open));

    internal bool SupportsLanguage(string language) =>
        _languages.IsValueCreated && _languages.Value.IsCompletedSuccessfully && _languages.Value.Result.Contains(language);

    internal Task LoadLanguagesAsync() => _languages.Value;

    private static async Task<IReadOnlySet<string>> ReadLanguagesAsync(Func<(IServiceProvider Services, IAsyncDisposable Lifetime)> open)
    {
        var languages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (services, lifetime) = open();
        await using (lifetime)
        {
            foreach (var handler in services.GetServices<IPortableExpressionHandler>())
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(handler.Language);
                if (!languages.Add(handler.Language))
                    throw new InvalidOperationException($"More than one portable expression handler is registered for language '{handler.Language}'.");
            }
        }
        return languages;
    }

    /// <inheritdoc />
    public INativeExpressionSession Open(CancellationToken cancellationToken)
    {
        var (services, lifetime) = open();
        try { return new Session(services.GetRequiredService<IPortableExpressionEvaluator>(), services, lifetime, warnings, cancellationToken); }
        catch
        {
            _ = lifetime.DisposeAsync().AsTask().ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
            throw;
        }
    }

    private sealed class Session(IPortableExpressionEvaluator evaluator, IServiceProvider services, IAsyncDisposable lifetime,
        IExecutionWarningSink? warnings, CancellationToken cancellationToken) : INativeExpressionSession
    {
        private static readonly JsonElement NoOptions = JsonSerializer.SerializeToElement(new JsonObject());
        private static readonly JsonElement Null = JsonSerializer.SerializeToElement<object?>(null);

        public JsonNode? Evaluate(HostExpression expression, IReadOnlyDictionary<string, JsonNode?> parameters, IReadOnlyDictionary<string, JsonNode?> variables)
        {
            // The mapper gives every expression its reading input's type, which Liquid normalizes its text by.
            var resultType = expression.ResultType ?? throw new InvalidOperationException($"The {expression.Language} expression names no result type.");
            var values = parameters.ToDictionary(p => p.Key, p => Element(p.Value), StringComparer.Ordinal);
            var definition = new ExpressionDefinition(
                expression.Language,
                expression.Text,
                expression.BoundaryResultType is { } boundary
                    ? boundary.Deserialize<ValueTypeDescriptor>(JsonBaseline.Options)!.ToTypeReference()
                    : new TypeReference(resultType),
                values.ToDictionary(p => p.Key, p => Binding(p.Key, p.Value), StringComparer.Ordinal),
                expression.Options is { } options ? JsonSerializer.SerializeToElement(options) : NoOptions,
                ExpressionCapabilityProfiles.BindingReadonlyV1);
            // Only an expression publication marked gets the lookup; any other reads its parameters alone (FR-013).
            var reads = expression.VariableReads is { } candidates ? new KernelVariableReads(candidates, variables) : null;
            var pending = evaluator.EvaluateAsync(new ExpressionEvaluationRequest(definition, values, reads, cancellationToken) { UndefinedAsNull = expression.UndefinedAsNull });
            if (!pending.IsCompleted)
            {
                // Observe the abandoned evaluation so that its failure is not left unobserved.
                _ = pending.AsTask().ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
                throw new InvalidOperationException($"The {expression.Language} expression did not complete synchronously.");
            }
            var result = pending.GetAwaiter().GetResult();
            if (reads is not null)
            {
                // A refused read faults the step even when the script caught the error the read raised (FR-017a).
                if (reads.Refusal is { } refusal) throw new InvalidOperationException(refusal);
                // A warning is reported for an evaluation that succeeded; a failed one faults the step instead.
                // It is recorded on the step's execution (#6795), and written to the host's log as before.
                foreach (var name in reads.Missing)
                {
                    var warning = new ExecutionWarning(VariableComputedRead.MissingNameWarning, VariableComputedRead.Absent(name).Warning!,
                        Details: new Dictionary<string, string>(StringComparer.Ordinal) { ["variable"] = name });
                    warnings?.Report(warning);
                    expression.Warn?.Invoke(new NativeWarning(warning.Code, warning.Message, warning.Severity == ExecutionWarningSeverity.Information, warning.Details));
                }
            }
            if (expression.BoundaryResultType.HasValue)
                result = ValidateBoundaryResult(result, definition.ResultType, expression.DefaultOnNull);
            return result.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : JsonNode.Parse(result.GetRawText());
        }

        private JsonElement ValidateBoundaryResult(JsonElement result, TypeReference target, bool defaultOnNull)
        {
            if (TypeAliasConvention.IsAny(target.Alias) && target.CollectionKind == CollectionKind.Single)
                return result;

            var registry = services.GetRequiredService<IWellKnownTypeRegistry>();
            if (!registry.TryGetTypeOrDefault(target.Alias, out var elementType))
                throw new NativeExpressionException($"The expression result type '{target.Alias}' is not registered.");

            var type = TypeReferenceFactory.Close(elementType, target);
            if (result.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                if (NullPolicyDefaults.AcceptsNull(target, registry, services.GetService<IVariableTypeDescriptorCatalog>()))
                    return Null;
                if (!defaultOnNull || !NullPolicyDefaults.TryGetTypeDefault(type, out var fallback))
                    throw new NativeExpressionException($"The expression returned null for non-nullable type '{target.ToDisplayString()}'.");
                warnings?.Report(new ExecutionWarning("VF-NULL-001",
                    $"A reusable boundary expression used the default of '{target.ToDisplayString()}' because DefaultOnNull is enabled.",
                    ExecutionWarningSeverity.Information));
                return JsonSerializer.SerializeToElement(fallback, type, JsonBaseline.Options);
            }

            try
            {
                _ = JsonConversionContract.For(type).Read(result, type, diagnostic => warnings?.Report(
                    ExecutionWarning.FromJsonConversion(diagnostic.Code, diagnostic.Path, diagnostic.TargetType, diagnostic.Converter, "graph")));
                return result;
            }
            catch (JsonException)
            {
                throw new NativeExpressionException($"The expression result does not match declared type '{target.ToDisplayString()}'.");
            }
        }

        public ValueTask DisposeAsync() => lifetime.DisposeAsync();

        private static JsonElement Element(JsonNode? value) => value is null ? Null : JsonSerializer.SerializeToElement(value);

        // A parameter keyed variables.<name> is a variable read that publishing pinned (spec 1222 FR-003): the script reads
        // it under the variables root, where every other parameter is an argument. Native has resolved its value from the
        // variable's declaring scope already, so the scope this binding names is never read.
        private static ExpressionParameterBinding Binding(string key, JsonElement value) =>
            ExpressionParameterSurfaces.TryGetVariableName(key, out var name)
                ? new VariableExpressionParameterBinding(ResolvedScope, name, ExpressionParameterSurfaces.Variables)
                : new LiteralExpressionParameterBinding(value);

        private const string ResolvedScope = "resolved";
    }
}

/// <summary>
/// Serves a kernel expression's computed and opaque variable reads (spec 1222 FR-008): each candidate publication
/// reported, by the name a script asks for, from the variables visible where the node runs. The kernel holds those in
/// memory, so a read is a lookup, and a value is copied only when read. A declared variable with no value reads null
/// (FR-006). A name that is no candidate is missing, and reads <c>undefined</c> (FR-011). A candidate the mapper could
/// not map, such as a transient variable (FR-017), is refused, and the refusal is kept here on the host side.
/// </summary>
internal sealed class KernelVariableReads : IExpressionVariableReader
{
    private static readonly JsonElement Null = JsonSerializer.SerializeToElement<object?>(null);
    private readonly Dictionary<string, HostVariableRead> _candidates = new(StringComparer.Ordinal);
    private readonly IReadOnlyDictionary<string, JsonNode?> _visible;
    private readonly List<string> _missing = [];

    public KernelVariableReads(IReadOnlyList<HostVariableRead> candidates, IReadOnlyDictionary<string, JsonNode?> visible)
    {
        _visible = visible;
        // Candidates come nearest scope first, so the first of a name is the one a script reads.
        foreach (var candidate in candidates) _candidates.TryAdd(candidate.Name, candidate);
        CandidateNames = [.. _candidates.Keys];
    }

    public IReadOnlyList<string> CandidateNames { get; }

    /// <summary>The first refused read, or null when none was refused. It names the variable, never a value.</summary>
    public string? Refusal { get; private set; }

    /// <summary>The names read that no candidate has, in first-read order, each once.</summary>
    public IReadOnlyList<string> Missing => _missing;

    public ExpressionVariableRead Read(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!_candidates.TryGetValue(name, out var candidate))
        {
            if (!_missing.Contains(name, StringComparer.Ordinal)) _missing.Add(name);
            return ExpressionVariableRead.Missing;
        }
        if (candidate.Variable is not { } variable)
        {
            var refusal = $"A script read variable '{name}' by a computed name, which this host refuses. {candidate.Refusal ?? "This host does not map the variable."}";
            Refusal ??= refusal;
            return ExpressionVariableRead.Refused(refusal);
        }
        return ExpressionVariableRead.Present(_visible.TryGetValue(variable, out var value) && value is not null ? JsonSerializer.SerializeToElement(value) : Null);
    }
}

/// <summary>
/// Writes a kernel expression's warnings to the host's log. The kernel keeps no warning record on an activity execution
/// yet, so the log is where an operator finds them. A line names no instance or node, which the sink is not given, and
/// an expression evaluated again, such as a loop's condition, writes its line again.
/// </summary>
internal sealed class LoggedExecutionWarnings(ILogger logger) : IExecutionWarningSink
{
    public void Report(ExecutionWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);
        // The message starts with the code.
        logger.LogWarning("A kernel expression reported {Message}", warning.Message);
    }
}
