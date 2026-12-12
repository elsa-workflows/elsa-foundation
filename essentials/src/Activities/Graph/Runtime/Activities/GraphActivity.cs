using JsonValueConversion = Elsa.Serialization.Core.JsonConversionContract;
using System.Text.Json;
using Elsa.Activities.Graph.Runtime.Models;
using Elsa.Activities.Graph.Runtime.Services;
using Elsa.Activities.Runtime.Core.Abstractions;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Services;

namespace Elsa.Activities.Graph.Runtime.Activities;

/// <summary>
/// Ordinary composite activity that opens one activity-execution scope and schedules the placed graph entry node.
/// It never starts a child workflow or executes a nested graph synchronously.
/// </summary>
[Activity(Icon = "Network")]
public sealed class GraphActivity(
    GraphActivityDescriptor descriptor,
    GraphActivityScopeFactory scopeFactory,
    GraphActivityRecovery recovery,
    IDurableValueStateStore durableValueStateStore,
    IPortableExpressionEvaluator? portableExpressionEvaluator,
    IWellKnownTypeRegistry? wellKnownTypeRegistry)
    : StructuralActivity,
        IRuntimeStructuralActivity,
        IRuntimeActivityChildCompletionHandler,
        IRuntimeActivityChildFaultHandler,
        IRuntimeActivityChildNotificationHandler,
        IRuntimeLiveChildActivityConsumer,
        IRuntimeActivityCheckpointParticipant
{
    public GraphActivity(
        GraphActivityDescriptor descriptor,
        GraphActivityScopeFactory scopeFactory,
        GraphActivityRecovery recovery,
        IDurableValueStateStore durableValueStateStore)
        : this(descriptor, scopeFactory, recovery, durableValueStateStore, null, null)
    {
    }

    /// <summary>The fault code when a <c>Complete</c> node names a reference key this boundary does not declare.</summary>
    public const string CompleteOutcomeUnknownFaultCode = "activity.graph.complete.outcome-unknown";

    /// <summary>
    /// The fault code when the entry completes naturally in a body whose outcomes come only from <c>Complete</c> nodes.
    /// </summary>
    public const string EntryCompletedWithoutMappingFaultCode = "activity.graph.entry-completed-without-mapping";

    private IRuntimeTypeNullability? _typeDescriptors;
    internal GraphActivity WithTypeDescriptors(IRuntimeTypeNullability? descriptors)
    {
        _typeDescriptors = descriptors;
        return this;
    }

    private OutcomeSelection? _completeSelection;
    private OutcomeSelection? _mappedSelection;
    private readonly IPortableExpressionEvaluator? _portableExpressionEvaluator = portableExpressionEvaluator;
    private readonly IWellKnownTypeRegistry? _wellKnownTypeRegistry = wellKnownTypeRegistry;

    public GraphActivityDescriptor Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public ValueTask<RuntimeStructuralContinuation> ExecuteStructureAsync(IRuntimeActivityExecutionContext runtimeContext)
    {
        ArgumentNullException.ThrowIfNull(runtimeContext);
        _completeSelection = null;
        _mappedSelection = null;
        ValidatePinnedDescriptor(runtimeContext);
        EnsureEntryIsDirectChild(runtimeContext.ExecutableNode, Descriptor.EntryNodeId);

        var outerActivityExecutionId = runtimeContext.ActivityExecutionState.Execution.ActivityExecutionId;
        var provenance = ActivitySchedulingProvenance.From(
            runtimeContext.WorkflowExecutionId,
            parentActivityExecutionId: outerActivityExecutionId,
            schedulingActivityExecutionId: outerActivityExecutionId,
            branchId: runtimeContext.ActivityExecutionState.BranchId,
            iterationId: runtimeContext.ActivityExecutionState.IterationId,
            executionPathId: runtimeContext.ActivityExecutionState.Provenance.ExecutionPathId,
            executionScopeId: outerActivityExecutionId,
            schedulingCause: "graph-entry",
            metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["graph.definitionId"] = Descriptor.DefinitionId,
                ["graph.definitionVersionId"] = Descriptor.DefinitionVersionId,
                ["graph.templateHash"] = Descriptor.TemplateHash
            });

        runtimeContext.ScheduleChildActivity(
            Descriptor.EntryNodeId,
            outerActivityExecutionId,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["graph.executionScopeId"] = outerActivityExecutionId,
                ["graph.templateHash"] = Descriptor.TemplateHash
            },
            provenance);

        return ValueTask.FromResult(RuntimeStructuralContinuation.Defer);
    }

    public ValueTask<RuntimeStructuralContinuation> OnChildCompletedAsync(ActivityChildCompletedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!StringComparer.Ordinal.Equals(context.CompletedChildExecutableNodeId, Descriptor.EntryNodeId))
        {
            throw new InvalidOperationException(
                $"Graph boundary received completion from '{context.CompletedChildExecutableNodeId}', but its direct entry node is '{Descriptor.EntryNodeId}'.");
        }

        RequireRuntimeContext(context.ParentContext);
        if (Descriptor.OutcomeMappings.Count == 0 && Descriptor.CompleteOutcomes.Count != 0)
        {
            // Every boundary outcome is reached through Complete nodes, so a body that ends without reaching one has
            // selected none; inventing Done would emit an outcome the contract may not declare.
            return ValueTask.FromResult(RuntimeStructuralContinuation.Faulted(new ActivityFault(
                EntryCompletedWithoutMappingFaultCode,
                $"Graph entry '{Descriptor.EntryNodeId}' completed without reaching a Complete node, and no outcome mapping covers natural completion.")));
        }

        if (Descriptor.OutcomeMappings.Count == 0)
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Complete());
        }

        // The entry may select several of its outcomes or none (spec 1208): every selected name that has a mapping
        // selects its boundary outcome, in selection order. A name without a mapping is like an unconnected outcome: its
        // path ends there (FR-020). With no mapped name the boundary completes with an empty selection, so its caller
        // follows no outgoing connection (FR-004).
        var boundaryOutcomeNames = context.OutcomeNames
            .SelectMany(outcomeName => Descriptor.OutcomeMappings.Where(mapping => StringComparer.Ordinal.Equals(mapping.SourceOutcomeName, outcomeName)))
            .Select(mapping => mapping.BoundaryOutcomeName)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (boundaryOutcomeNames.Length == 0)
        {
            _mappedSelection = OutcomeSelection.Empty;
            return ValueTask.FromResult(RuntimeStructuralContinuation.Complete(_mappedSelection));
        }

        _mappedSelection = OutcomeSelection.Named(boundaryOutcomeNames);
        return ValueTask.FromResult(RuntimeStructuralContinuation.Complete(_mappedSelection));
    }

    /// <summary>
    /// Handles the exit a <c>Complete</c> node anywhere in this body sends to its nearest graph boundary: selects the
    /// declared outcome, durably cancels the rest of the body (the entry's whole subtree) in the same commit, and
    /// completes. A boundary that is no longer running never sees a later exit, so the first committed one wins.
    /// </summary>
    public ValueTask<RuntimeStructuralContinuation> OnChildNotifiedAsync(
        IRuntimeActivityExecutionContext context,
        ActivityChildNotifiedContext notification)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(notification);
        if (!StringComparer.Ordinal.Equals(notification.Code, GraphCompleteNotification.Code))
            return ValueTask.FromResult(RuntimeStructuralContinuation.Defer);

        var referenceKeys = ReadCompleteOutcomeReferenceKeys(notification);
        if (referenceKeys.Count == 0)
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Faulted(new ActivityFault(
                CompleteOutcomeUnknownFaultCode,
                $"Complete node '{notification.NotifyingChildExecutableNodeId}' names no boundary outcome, so graph activity '{context.ExecutableNode.ExecutableNodeId}' cannot complete with one.")));
        }

        var computed = ReadComputed(notification);
        var boundaryOutcomeNames = new List<string>(referenceKeys.Count);
        foreach (var referenceKey in referenceKeys)
        {
            // A computed outcome (spec 1248) may name an outcome by reference key or, failing that, by name, exactly.
            var completeOutcome = referenceKey is null
                ? null
                : Descriptor.CompleteOutcomes.FirstOrDefault(x => StringComparer.Ordinal.Equals(x.ReferenceKey, referenceKey))
                  ?? (computed is null ? null : Descriptor.CompleteOutcomes.FirstOrDefault(x => StringComparer.Ordinal.Equals(x.BoundaryOutcomeName, referenceKey)));
            if (completeOutcome is null)
            {
                return ValueTask.FromResult(RuntimeStructuralContinuation.Faulted(new ActivityFault(
                    CompleteOutcomeUnknownFaultCode,
                    computed is { } value
                        ? $"Complete node {value.Name} computed {value.Value}, which names '{referenceKey}', an outcome graph activity '{context.ExecutableNode.ExecutableNodeId}' does not declare. It declares {string.Join(", ", Descriptor.CompleteOutcomes.Select(x => StringComparer.Ordinal.Equals(x.ReferenceKey, x.BoundaryOutcomeName) ? $"'{x.ReferenceKey}'" : $"'{x.BoundaryOutcomeName}' ('{x.ReferenceKey}')"))}."
                        : $"Complete node '{notification.NotifyingChildExecutableNodeId}' names boundary outcome '{referenceKey}', which graph activity '{context.ExecutableNode.ExecutableNodeId}' does not declare.")));
            }

            if (!boundaryOutcomeNames.Contains(completeOutcome.BoundaryOutcomeName, StringComparer.Ordinal))
                boundaryOutcomeNames.Add(completeOutcome.BoundaryOutcomeName);
        }

        // A Complete exit may name several boundary outcomes; the boundary passes every one to its parent (FR-032).
        _completeSelection = OutcomeSelection.Named(boundaryOutcomeNames);
        foreach (var child in context.GetLiveChildActivities())
            context.RequestChildSubtreeCancellation(child.ActivityExecutionId, "graph-complete");

        return ValueTask.FromResult(RuntimeStructuralContinuation.Complete(_completeSelection));
    }

    public ValueTask<RuntimeStructuralContinuation> OnChildFaultedAsync(ActivityChildFaultedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        RequireRuntimeContext(context.ParentContext);
        throw recovery.NewBoundaryFault(context);
    }

    public async ValueTask<IReadOnlyCollection<RuntimeStateChange<DurableValueState>>> PrepareEntryCheckpointAsync(
        IRuntimeActivityExecutionContext context,
        IReadOnlyDictionary<string, object?> effectiveInputs,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(effectiveInputs);
        ValidatePinnedDescriptor(context);

        var outerActivityExecutionId = context.ActivityExecutionState.Execution.ActivityExecutionId;
        var isRetry = (context.ActivityExecutionState.Attempt ?? context.ActivityExecutionState.Provenance.Attempt)?.AttemptNumber > 1;
        GraphActivityScope scope;
        if (isRetry)
        {
            var persistedValues = await durableValueStateStore.ListAllDurableValueStatesAsync(context.WorkflowExecutionId, cancellationToken);
            var retryInputs = persistedValues
                .Where(value => StringComparer.Ordinal.Equals(value.SourceActivityExecutionId, outerActivityExecutionId))
                .Where(value => value.Metadata.ContainsKey(RuntimeMetadataKeys.RetrySourceActivityExecutionId))
                .Where(value => value.Metadata.TryGetValue(RuntimeMetadataKeys.BoundaryValueRole, out var role) && StringComparer.Ordinal.Equals(role, "input"))
                .ToArray();
            foreach (var input in Descriptor.Inputs)
            {
                if (retryInputs.Any(row => row.Metadata.GetValueOrDefault(RuntimeMetadataKeys.BoundaryReferenceKey) == input.ReferenceKey)) continue;
                var isKnownAbsent = false;
                if (context.ActivityExecutionState.Provenance.Metadata.TryGetValue(RuntimeMetadataKeys.RetryAbsentBoundaryInputs, out var absentJson))
                {
                    using var absent = JsonDocument.Parse(absentJson);
                    isKnownAbsent = absent.RootElement.ValueKind == JsonValueKind.Array && absent.RootElement.EnumerateArray()
                        .Any(key => key.ValueKind == JsonValueKind.String && StringComparer.Ordinal.Equals(key.GetString(), input.ReferenceKey));
                }
                if (!isKnownAbsent || input.Default is not null || Descriptor.RequiredInputReferenceKeys.Contains(input.ReferenceKey, StringComparer.Ordinal))
                    throw new InvalidOperationException($"A graph boundary retry has no effective captured input snapshot for '{input.ReferenceKey}'.");
            }
            scope = scopeFactory.Rehydrate(Descriptor, context.WorkflowExecutionId, outerActivityExecutionId, retryInputs);
        }
        else
        {
            scope = scopeFactory.Create(Descriptor, context.WorkflowExecutionId, outerActivityExecutionId);
        }
        var inputsByReferenceKey = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var input in Descriptor.Inputs)
        {
            var runtimeName = input.Name ?? input.ReferenceKey;
            if (effectiveInputs.TryGetValue(runtimeName, out var value) ||
                (!StringComparer.Ordinal.Equals(runtimeName, input.ReferenceKey) && effectiveInputs.TryGetValue(input.ReferenceKey, out value)))
            {
                inputsByReferenceKey[input.ReferenceKey] = value;
            }
        }

        scope.WithInputPolicies(context.ActivityExecutionState.InputSnapshot?.Values);
        var evaluator = NewEvaluator(scope, context);
        var capturedInputs = isRetry
            ? []
            : await scope.CaptureInputsAsync(
                Descriptor.Inputs,
                inputsByReferenceKey,
                Descriptor.RequiredInputReferenceKeys.ToHashSet(StringComparer.Ordinal),
                evaluator,
                capturedAt,
                cancellationToken);
        var initializedVariables = await scope.WithTypes(_wellKnownTypeRegistry, _typeDescriptors).InitializeVariablesAsync(
            Descriptor.Variables,
            evaluator,
            capturedAt,
            cancellationToken);

        return ToChanges(capturedInputs.Concat(initializedVariables));
    }

    public async ValueTask<RuntimeActivityCompletionCheckpointPreparation> PrepareCompletionCheckpointAsync(
        IRuntimeActivityExecutionContext context,
        IReadOnlyCollection<DurableValueState> persistedValues,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(persistedValues);
        ValidatePinnedDescriptor(context);

        var outerActivityExecutionId = context.ActivityExecutionState.Execution.ActivityExecutionId;
        var scopeValues = persistedValues
            .Where(value => StringComparer.Ordinal.Equals(value.SourceActivityExecutionId, outerActivityExecutionId))
            .Where(value => value.Metadata.TryGetValue(RuntimeMetadataKeys.BoundaryExecutionScopeId, out var scopeId) &&
                            StringComparer.Ordinal.Equals(scopeId, outerActivityExecutionId))
            .ToArray();
        var scope = scopeFactory.Rehydrate(
            Descriptor,
            context.WorkflowExecutionId,
            outerActivityExecutionId,
            scopeValues);
        var capturedOutputs = await scope.CaptureOutputsAsync(
            Descriptor.Outputs,
            Descriptor.OutputMappings,
            Descriptor.RequiredOutputReferenceKeys.ToHashSet(StringComparer.Ordinal),
            NewEvaluator(scope, context, evaluatingOutputs: true),
            capturedAt,
            cancellationToken);

        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var output in Descriptor.Outputs)
        {
            var captured = await scope.ReadOutputAsync(output.ReferenceKey, cancellationToken);
            if (captured.Exists)
            {
                var policy = DurableValuePolicies.Read(scope.Outputs[output.ReferenceKey]);
                var resultPolicy = context.ExecutableNode.ActivityContract?.Result.Policy;
                var destination = resultPolicy is null
                    ? new ValueProtectionPolicy(DurableValueLifecycle.Result, DurableValueStorage.Inline)
                    : ValuePolicyCombiner.ToProtectionPolicy(resultPolicy);
                if (!destination.Satisfies(policy))
                    throw new InvalidOperationException($"Graph output '{output.ReferenceKey}' cannot return a value whose protection policy its public result contract does not preserve.");
                result.Add(output.ReferenceKey, captured.Value);
            }
        }

        // A Complete exit selects its outcome even when the body has no outcome mappings. Without mappings and without a
        // Complete exit the boundary chose no branch: an unspecified selection, the same one its structural continuation
        // carries (spec 1208 FR-003).
        var selection = _completeSelection is not null && Descriptor.CompleteOutcomes.Count != 0
            ? _completeSelection
            : Descriptor.OutcomeMappings.Count == 0
            ? OutcomeSelection.Unspecified
            : _mappedSelection ?? throw new InvalidOperationException(
                "A graph boundary with explicit outcome mappings cannot checkpoint completion before selecting an outcome.");
        return new RuntimeActivityCompletionCheckpointPreparation(
            ToChanges(capturedOutputs),
            ActivityTransition.Complete<IReadOnlyDictionary<string, object?>>(result, selection));
    }

    private GraphActivityTypedExpressionEvaluator NewEvaluator(GraphActivityScope scope, IActivityExecutionContext context, bool evaluatingOutputs = false) =>
        async (expression, expectedType, target, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            IExecutionWarningSink? warnings = context.Warnings is null ? null : new GraphEvaluationWarnings(context.Warnings, scope);
            if (StringComparer.OrdinalIgnoreCase.Equals(expression.Syntax, "Literal") ||
                StringComparer.OrdinalIgnoreCase.Equals(expression.Syntax, "Object"))
            {
                return CoerceExpressionResult(expression.Value, expectedType, context, target, warnings);
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(expression.Syntax, "Input"))
            {
                var referenceKey = ReadInputReferenceKey(expression);
                var input = Descriptor.Inputs.FirstOrDefault(input => StringComparer.Ordinal.Equals(input.ReferenceKey, referenceKey))
                    ?? throw new InvalidOperationException($"Graph Input expression references undeclared input '{referenceKey}'.");
                scope.RecordExpressionPolicy(target, scope.Inputs.Values.Where(row => row.Metadata.GetValueOrDefault(RuntimeMetadataKeys.BoundaryReferenceKey) == referenceKey));
                var value = await ReadDeclaredInputAsync(scope, input, cancellationToken);
                return CoerceExpressionResult(value, expectedType, context, target, warnings);
            }

            if (evaluatingOutputs && StringComparer.OrdinalIgnoreCase.Equals(expression.Syntax, "Variable"))
            {
                if (!VariableReference.TryParse(expression.Value, out var reference) || reference is null || string.IsNullOrWhiteSpace(reference.ReferenceKey))
                    throw new InvalidOperationException("A graph Variable output mapping must name a variable by its reference key.");
                if (!reference.IsWorkflowScope && reference.DeclaringScopeId != "activity-graph")
                    throw new InvalidOperationException($"Variable scope '{reference.DeclaringScopeId}' is not visible at graph completion.");
                if (!Descriptor.Variables.Any(variable => StringComparer.Ordinal.Equals(variable.ReferenceKey, reference.ReferenceKey)))
                    throw new InvalidOperationException($"Graph Variable output mapping references undeclared variable '{reference.ReferenceKey}'.");

                scope.RecordExpressionPolicy(target, scope.Variables.Values.Where(row => row.Metadata.GetValueOrDefault(RuntimeMetadataKeys.BoundaryReferenceKey) == reference.ReferenceKey));
                var captured = await scope.ReadVariableAsync(reference.ReferenceKey, cancellationToken);
                if (!captured.Exists)
                    throw new InvalidOperationException($"Graph variable '{reference.ReferenceKey}' has no captured value for this invocation.");
                return CoerceExpressionResult(captured.Value, expectedType, context, target, warnings);
            }

            var portableEvaluator = _portableExpressionEvaluator
                ?? throw new InvalidOperationException(
                    $"Graph expression syntax '{expression.Syntax}' requires a registered '{nameof(IPortableExpressionEvaluator)}'.");
            var expected = ReadType(expectedType);
            var parameterValues = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var parameterBindings = new Dictionary<string, ExpressionParameterBinding>(StringComparer.Ordinal);
            var argumentNames = new HashSet<string>(StringComparer.Ordinal);
            if (!PortableExpressionSource.TryRead(expression.Value, evaluatingOutputs, out var source))
                throw new InvalidOperationException($"Graph expression syntax '{expression.Syntax}' requires portable source text.");

            foreach (var input in Descriptor.Inputs)
            {
                var name = source.UsesReferenceKeys ? input.ReferenceKey : input.Name ?? input.ReferenceKey;
                if (string.IsNullOrWhiteSpace(name) || !argumentNames.Add(name))
                    throw new InvalidOperationException($"Graph argument name '{name}' is blank or declared more than once.");

                var value = ToJsonElement(await ReadDeclaredInputAsync(scope, input, cancellationToken));
                parameterValues.Add(name, value);
                parameterBindings.Add(name, new LiteralExpressionParameterBinding(value));
            }

            var ambientVariables = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var variableNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var variable in Descriptor.Variables)
            {
                if (!variableNames.Add(variable.Name))
                    throw new InvalidOperationException($"Graph variable name '{variable.Name}' is declared more than once and cannot be exposed through variables.");

                // A declared variable with no value reads its supported type default, or null.
                var captured = await scope.ReadVariableAsync(variable.ReferenceKey, cancellationToken);
                var variableType = ReadType(variable.Type);
                object? initial = null;
                if (!NullPolicyDefaults.AcceptsNull(variableType.ToTypeReference(), _wellKnownTypeRegistry, _typeDescriptors) &&
                    _wellKnownTypeRegistry?.TryGetTypeOrDefault(variableType.Alias, out var clrType) == true)
                    NullPolicyDefaults.TryGetTypeDefault(clrType, out initial);
                ambientVariables.Add(variable.Name, captured.Exists ? ToJsonElement(captured.Value) : JsonValueConversion.SerializeToElement(initial));
            }

            scope.RecordExpressionPolicy(target, scope.Inputs.Values.Concat(scope.Variables.Values));
            var definition = new ExpressionDefinition(
                expression.Syntax,
                source.Text,
                expected.ToTypeReference(),
                parameterBindings,
                JsonValueConversion.SerializeToElement(new Dictionary<string, object?>()),
                ExpressionCapabilityProfiles.BindingReadonlyV1);
            // The graph's own variables are read by name through the variables root (spec 1222): a graph expression is
            // evaluated in-process from the graph scope, so the values are already here and every name is looked up.
            var request = new ExpressionEvaluationRequest(
                definition,
                parameterValues,
                ambientVariables.Count == 0 ? null : new GraphVariableReader(ambientVariables),
                cancellationToken) { UndefinedAsNull = context.UndefinedAsNull, Warnings = warnings };
            var result = await portableEvaluator.EvaluateAsync(request);
            return CoerceExpressionResult(result, expectedType, context, target, warnings);
        };

    private sealed class GraphEvaluationWarnings(IExecutionWarningSink sink, GraphActivityScope scope) : IExecutionWarningSink
    {
        public void Report(ExecutionWarning warning)
        {
            var protect = scope.Inputs.Values.Concat(scope.Variables.Values).Select(DurableValuePolicies.Read)
                .Any(policy => policy.HidesValue() || !string.IsNullOrWhiteSpace(policy.RedactionMode) || !string.IsNullOrWhiteSpace(policy.RetentionPolicy));
            sink.Report(protect ? warning.ProtectedForm ?? warning : warning);
        }
    }

    private async ValueTask<object?> ReadDeclaredInputAsync(GraphActivityScope scope, GraphActivityInputDescriptor input, CancellationToken cancellationToken)
    {
        var captured = await scope.ReadInputAsync(input.ReferenceKey, cancellationToken);
        if (captured.Exists) return captured.Value;
        if (Descriptor.RequiredInputReferenceKeys.Contains(input.ReferenceKey, StringComparer.Ordinal))
            throw new InvalidOperationException($"Required graph input '{input.ReferenceKey}' has no captured value.");
        var type = ReadType(input.Type).ToTypeReference();
        if (NullPolicyDefaults.AcceptsNull(type, _wellKnownTypeRegistry, _typeDescriptors)) return null;
        object? initial;
        if (type.CollectionKind == CollectionKind.Single &&
            (_wellKnownTypeRegistry?.TryGetTypeOrDefault(type.Alias, out var clrType) == true
                ? NullPolicyDefaults.TryGetTypeDefault(clrType, out initial)
                : NullPolicyDefaults.TryGetTypeDefault(type.Alias, out initial))) return initial;
        throw new InvalidOperationException($"VF-ACT-003: Graph input '{input.ReferenceKey}' requires a declared default.");
    }

    private object? CoerceExpressionResult(object? value, JsonElement expectedType, IActivityExecutionContext context, string target, IExecutionWarningSink? warnings)
    {
        var descriptor = ReadType(expectedType);
        var alias = descriptor.Alias;
        if (TypeAliasConvention.IsAny(alias))
            return value is JsonElement element ? element.Clone() : value;

        var registry = _wellKnownTypeRegistry
            ?? throw new InvalidOperationException(
                $"Graph expression result type '{alias}' requires a well-known type registry.");
        if (!registry.TryGetTypeOrDefault(alias, out var elementType) || elementType == typeof(object))
        {
            throw new InvalidOperationException($"Graph expression result type alias '{alias}' is not registered.");
        }

        var targetType = TypeReferenceFactory.Close(elementType, descriptor.CollectionKind);
        var json = ToJsonElement(value);
        if (json.ValueKind == JsonValueKind.Null)
        {
            if (NullPolicyDefaults.AcceptsNull(descriptor.ToTypeReference(), registry, _typeDescriptors)) return null;
            if (!context.DefaultOnNull || !NullPolicyDefaults.TryGetTypeDefault(targetType, out var typeDefault))
                throw new InvalidOperationException($"VF-ACT-004: {target} returned null for non-nullable type '{alias}'.");
            context.Warnings?.Report(new ExecutionWarning("VF-NULL-001", $"{target} of type '{alias}' used its type default because DefaultOnNull is enabled.", ExecutionWarningSeverity.Information));
            return typeDefault;
        }

        try
        {
            var typed = Elsa.Serialization.Core.JsonConversionContract.For(targetType).Read(json, targetType, diagnostic => warnings?.Report(
                Elsa.Expressions.Core.Models.ExecutionWarning.FromJsonConversion(diagnostic.Code, diagnostic.Path, diagnostic.TargetType, diagnostic.Converter, "graph")));
            return value is JsonElement ? json.Clone() : typed;
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                $"Graph expression result does not match declared type '{alias}' ({descriptor.CollectionKind}).",
                exception);
        }
    }

    private static ValueTypeDescriptor ReadType(JsonElement type)
    {
        if (type.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("A graph expression target type must be a JSON object.");
        return JsonValueConversion.Deserialize<ValueTypeDescriptor>(type.GetRawText())
               ?? throw new InvalidOperationException("A graph expression target type resolved to null.");
    }

    private static JsonElement ToJsonElement(object? value) => value switch
    {
        JsonElement element => element.Clone(),
        null => JsonValueConversion.SerializeToElement<object?>(null),
        _ => JsonValueConversion.SerializeToElement(value, value.GetType())
    };

    private static string ReadInputReferenceKey(GraphActivityExpression expression)
    {
        if (expression.Value.ValueKind != JsonValueKind.Object ||
            !expression.Value.TryGetProperty("referenceKey", out var referenceKey) ||
            referenceKey.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(referenceKey.GetString()))
        {
            throw new InvalidOperationException("A graph Input expression must name its public input using a non-empty referenceKey.");
        }

        return referenceKey.GetString()!;
    }

    private static IReadOnlyCollection<RuntimeStateChange<DurableValueState>> ToChanges(
        IEnumerable<DurableValueState> states) =>
        states.Select(state => new RuntimeStateChange<DurableValueState>(
            state.DurableValueId,
            RuntimeStateChangeOperation.Upsert,
            state,
            state.Metadata)).ToArray();

    private void ValidatePinnedDescriptor(IRuntimeActivityExecutionContext context)
    {
        var runtimeDescriptor = context.ExecutableNode.Descriptor;
        if (!StringComparer.Ordinal.Equals(runtimeDescriptor.ConsumerKey, WellKnownRuntimeActivityConsumers.GraphActivity) ||
            !StringComparer.Ordinal.Equals(runtimeDescriptor.SchemaVersion, RuntimeActivityDescriptor.InitialSchemaVersion))
        {
            throw new InvalidOperationException(
                $"Graph activity '{context.ExecutableNode.ExecutableNodeId}' is pinned to unsupported consumer/schema " +
                $"'{runtimeDescriptor.ConsumerKey}/{runtimeDescriptor.SchemaVersion}'.");
        }

        if (context.ExecutableNode.Metadata.TryGetValue("graph.templateHash", out var pinnedHash) &&
            !StringComparer.Ordinal.Equals(pinnedHash, Descriptor.TemplateHash))
        {
            throw new InvalidOperationException(
                $"Graph activity descriptor hash '{Descriptor.TemplateHash}' does not match pinned node hash '{pinnedHash}'.");
        }
    }

    private static void EnsureEntryIsDirectChild(ExecutableNode boundary, string entryNodeId)
    {
        if (boundary.ChildSlots
            .SelectMany(slot => slot.Activities)
            .Any(child => StringComparer.Ordinal.Equals(child.ExecutableNodeId, entryNodeId)))
            return;

        throw new InvalidOperationException(
            $"Graph entry node '{entryNodeId}' is not a direct child of boundary node '{boundary.ExecutableNodeId}'.");
    }

    /// <summary>The computed value and the Complete's name a computed exit carries (spec 1248); null for a literal exit.</summary>
    private static (string Value, string Name)? ReadComputed(ActivityChildNotifiedContext notification)
    {
        if (notification.Payload is not { ValueKind: JsonValueKind.Object } payload ||
            !payload.TryGetProperty(GraphCompleteNotification.ComputedValuePayloadKey, out var value) ||
            value.ValueKind != JsonValueKind.String)
            return null;
        var name = payload.TryGetProperty(GraphCompleteNotification.CompleteNamePayloadKey, out var display) &&
                   display.ValueKind == JsonValueKind.String &&
                   !StringComparer.Ordinal.Equals(display.GetString(), notification.NotifyingChildExecutableNodeId)
            ? $"'{display.GetString()}' ({notification.NotifyingChildExecutableNodeId})"
            : $"'{notification.NotifyingChildExecutableNodeId}'";
        return (value.GetString()!, name);
    }

    // A non-string entry reads as null, which no declared boundary outcome matches, so it faults as an unknown outcome.
    private static IReadOnlyList<string?> ReadCompleteOutcomeReferenceKeys(ActivityChildNotifiedContext notification)
    {
        if (notification.Payload is not { ValueKind: JsonValueKind.Object } payload)
            return [];
        if (payload.TryGetProperty(GraphCompleteNotification.OutcomesPayloadKey, out var outcomes) && outcomes.ValueKind == JsonValueKind.Array)
            return outcomes.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null).ToArray();
        return payload.TryGetProperty(GraphCompleteNotification.OutcomePayloadKey, out var outcome) && outcome.ValueKind == JsonValueKind.String
            ? [outcome.GetString()]
            : [];
    }

    private static IRuntimeActivityExecutionContext RequireRuntimeContext(IActivityExecutionContext context) =>
        context as IRuntimeActivityExecutionContext
        ?? throw new InvalidOperationException("GraphActivity requires an Elsa runtime activity execution context.");

}

/// <summary>Serves a graph expression's variable reads from the graph scope's values, by name; a missing name reads undefined.</summary>
internal sealed class GraphVariableReader(IReadOnlyDictionary<string, JsonElement> values) : IExpressionVariableReader
{
    public IReadOnlyList<string> CandidateNames { get; } = values.Keys.Order(StringComparer.Ordinal).ToArray();

    public ExpressionVariableRead Read(string name) =>
        values.TryGetValue(name, out var value) ? ExpressionVariableRead.Present(value) : ExpressionVariableRead.Missing;
}
