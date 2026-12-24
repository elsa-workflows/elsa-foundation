using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Elsa3.Mapping.Conversion;
using System.Text.Json.Nodes;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa3.Mapping.ActivityMap.Rewrites;
using Elsa3.Mapping.Internal;
using Elsa3.Models;
using Elsa.Serialization.Core;
using System.Reflection;

namespace Elsa3.Mapping.Services;

/// <summary>
/// Importer-local pass-two implementation. It validates the Elsa 3 reference graph and rewrites a
/// private definition clone into ordinary Elsa 4 authored bindings before the design mapper sees it.
/// </summary>
public sealed class Elsa3ValueFlowLowerer(Elsa3ExpressionRewriter expressionRewriter, IWellKnownTypeRegistry typeRegistry)
{
    public IReadOnlyList<Elsa3MigrationDiagnostic> Lower(
        Elsa3WorkflowDefinition definition,
        Elsa3MemoryReferenceInventory inventory,
        IReadOnlyDictionary<string, string> diagnosticMetadata,
        IReadOnlyDictionary<Elsa3Activity, string>? jsonPaths = null,
        Func<Elsa3Activity, string, string>? sourceNameOf = null,
        Func<Elsa3Activity, string, bool>? isScriptBody = null,
        IReadOnlySet<string>? containerVariableIds = null,
        IReadOnlyDictionary<string, string>? memoryAliases = null,
        bool isReusable = false,
        Func<Elsa3Activity, string, TypeReference?>? inputTypeOf = null,
        Func<Elsa3Activity, IReadOnlyList<(string Name, string ScopeNodeId)>>? ancestorScopeNames = null,
        Func<Elsa3Activity, string?>? activityTypeKeyOf = null) =>
        LowerCore(definition, inventory, diagnosticMetadata, jsonPaths, sourceNameOf, isScriptBody,
            containerVariableIds, memoryAliases, isReusable, inputTypeOf, ancestorScopeNames, null, activityTypeKeyOf);

    internal IReadOnlyList<Elsa3MigrationDiagnostic> Lower(Elsa3ConversionPlan plan, Elsa3MemoryReferenceInventory inventory,
        Func<Elsa3Activity, IReadOnlyList<(string Name, string ScopeNodeId)>> ancestorScopeNames) =>
        LowerCore(plan.Definition, inventory, plan.Request.DiagnosticMetadata, plan.JsonPaths, plan.SourceName,
            (node, property) => plan.Find(node)?.ScriptProperty is { } script && StringComparer.Ordinal.Equals(script, property),
            plan.Nodes.Values.SelectMany(node => node.Variables).Select(variable => variable.Definition.ReferenceKey).ToHashSet(StringComparer.Ordinal),
            plan.MemoryAliases, plan.Request.IsReusable,
            (node, name) => plan.Find(node)?.Resolved?.Inputs
                .FirstOrDefault(input => input.ReferenceKey.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                                         input.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Type,
            ancestorScopeNames, plan, node => plan.Find(node)?.Resolved?.ActivityTypeKey);

    private IReadOnlyList<Elsa3MigrationDiagnostic> LowerCore(
        Elsa3WorkflowDefinition definition,
        Elsa3MemoryReferenceInventory inventory,
        IReadOnlyDictionary<string, string> diagnosticMetadata,
        IReadOnlyDictionary<Elsa3Activity, string>? jsonPaths,
        Func<Elsa3Activity, string, string>? sourceNameOf,
        Func<Elsa3Activity, string, bool>? isScriptBody,
        IReadOnlySet<string>? containerVariableIds,
        IReadOnlyDictionary<string, string>? memoryAliases,
        bool isReusable,
        Func<Elsa3Activity, string, TypeReference?>? inputTypeOf,
        Func<Elsa3Activity, IReadOnlyList<(string Name, string ScopeNodeId)>>? ancestorScopeNames,
        Elsa3ConversionPlan? plan,
        Func<Elsa3Activity, string?>? activityTypeKeyOf)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(diagnosticMetadata);
        var input = new DiagnosticScope(diagnosticMetadata, definition.DefinitionId);

        var diagnostics = new List<Elsa3MigrationDiagnostic>();
        var properties = CollectProperties(definition.Root, inventory, jsonPaths, sourceNameOf ?? ((_, name) => name)).ToArray();
        var nodeOrder = inventory.Nodes
            .Select((node, index) => (node.ActivityNodeId, index))
            .ToDictionary(item => item.ActivityNodeId, item => item.index, StringComparer.Ordinal);
        var outputs = inventory.Occurrences
            .Where(occurrence => occurrence.Direction == Elsa3PropertyDirection.Output)
            .ToArray();
        var outputsByMemory = outputs
            .GroupBy(occurrence => occurrence.MemoryReferenceId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var variablesById = definition.Variables
            .Where(variable => !string.IsNullOrWhiteSpace(variable.Id))
            .GroupBy(variable => variable.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

        var containerVariables = containerVariableIds ?? new HashSet<string>(StringComparer.Ordinal);
        var accessors = new AccessorScope(isReusable, ActivityAccessorNames(definition.Root))
        {
            SetValueTypes = (plan?.Nodes.Values ?? Enumerable.Empty<Elsa3NodePlan>())
                .Where(node => node.Intrinsic is { Kind: Elsa.Workflows.Design.Core.Models.AuthoredWorkflowIntrinsicKind.Set, ValueType: not null })
                .ToDictionary(node => node.Node, node => node.Intrinsic!.ValueType!, (IEqualityComparer<Elsa3Activity>)ReferenceEqualityComparer.Instance),
            // A workflow variable by its name; a container's variable by its id, which is all the Set still carries.
            SetVariableNames = (plan?.Nodes.Values ?? Enumerable.Empty<Elsa3NodePlan>())
                .Where(node => node.Intrinsic is { Kind: Elsa.Workflows.Design.Core.Models.AuthoredWorkflowIntrinsicKind.Set, Variable: not null })
                .ToDictionary(
                    node => node.Node,
                    node => variablesById.TryGetValue(node.Intrinsic!.Variable!.ReferenceKey, out var declared) ? declared[0].Name : node.Intrinsic!.Variable!.ReferenceKey,
                    (IEqualityComparer<Elsa3Activity>)ReferenceEqualityComparer.Instance),
            AncestorScopeNames = ancestorScopeNames ?? (_ => []),
            ContainerVariables = plan is null ? (_, _) => [] : (node, name) => ContainerVariables(plan, node, name),
            PassRead = plan is null ? (_, name) => Elsa3PassRead.None(name) : (node, name) => Elsa3LoopPassVariables.Resolve(plan, node, name),
            PassReachable = plan is null ? _ => [] : node => Elsa3LoopPassVariables.Reachable(plan, node),
            AccessorName = plan is null ? (_, _) => null : (node, matches) => Elsa3LoopPassVariables.AccessorName(plan, node, matches),
            BulkDispatchItem = plan is null ? _ => null : property =>
                StringComparer.Ordinal.Equals(property.PropertyName, "CorrelationId") && plan.BulkDispatchOfChild(property.Activity) is { } bulk
                    ? (bulk.BulkNodeId, bulk.ItemKey)
                    : null,
            InBulkDispatchBranch = plan is null ? _ => false : node => plan.BulkDispatchOfBranchNode(node) is not null,
            ObserveScriptOutcomes = plan is null ? null : (node, names, invalidDone, nativeCompletionAccess) =>
            {
                if (plan.Find(node) is not { } script) return;
                script.EffectiveScriptOutcomes = names;
                script.EffectiveScriptInvalidDoneSelection = invalidDone;
                script.EffectiveScriptNativeCompletionAccess = nativeCompletionAccess;
            }
        };
        var wrappedRefusals = WrappedResultRefusals(plan, properties, outputs, variablesById, containerVariables, isScriptBody, out var wrapped);
        if (wrapped.Count > 0)
        {
            accessors = accessors with
            {
                WrappedResults = wrapped,
                WrappedVariableNames = wrapped.Keys.Select(id => variablesById[id][0].Name).Order(StringComparer.Ordinal).ToArray(),
                WrappedNodeNames = plan!.Nodes.Keys
                    .Where(node => wrapped.Values.Contains(Elsa3ConversionDiagnostics.NodeId(node), StringComparer.Ordinal))
                    .SelectMany(node => new[] { Elsa3ConversionDiagnostics.NodeId(node), node.Name })
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase)
            };
        }
        // #6418: a dropped capture's slot holds nothing in Elsa 4, so every read of it is refused below. A container
        // variable's uses resolve through the container's scope, several declarations of one id are ambiguous, and an
        // undeclared slot with the id Elsa 3 gave a loop's per-pass variable is read by that per-pass name: there the
        // capture itself stays refused.
        var dropped = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var capture in plan?.DroppedCaptures ?? [])
        {
            var declared = variablesById.GetValueOrDefault(capture.MemoryId) ?? [];
            if (containerVariables.Contains(capture.MemoryId) || declared.Length > 1 ||
                declared.Length == 0 && Elsa3LoopPassVariables.IsPassVariableId(capture.MemoryId))
            {
                diagnostics.Add(capture.Refusal);
                continue;
            }

            dropped.TryAdd(capture.MemoryId, capture.NodeId);
            // A variable declared as the response type can hold nothing else, so the notice that asks for an Elsa 4 feature
            // to register that type would send the author after a component nothing needs.
            if (declared is [var variable] && IsHttpResponseType(variable.TypeName))
            {
                // The notice's path names the variable by its position; another variable may share the name.
                var noticePath = $"$.variables[{definition.Variables.IndexOf(variable)}]";
                plan!.Diagnostics.RemoveAll(diagnostic =>
                    diagnostic.Code == Elsa3ImportDiagnosticCodes.VariableTypeUnregistered &&
                    StringComparer.Ordinal.Equals(diagnostic.Path, noticePath));
            }
        }
        if (dropped.Count > 0)
        {
            // What else writes each slot: another activity's capture, or a Set Variable.
            var setTargets = (plan?.Nodes.Values ?? Enumerable.Empty<Elsa3NodePlan>())
                .Where(node => node.Intrinsic is { Kind: Elsa.Workflows.Design.Core.Models.AuthoredWorkflowIntrinsicKind.Set, Variable: not null })
                .Select(node => (Id: node.Intrinsic!.Variable!.ReferenceKey, NodeId: Elsa3ConversionDiagnostics.NodeId(node.Node)))
                .ToArray();
            accessors = accessors with
            {
                DroppedOtherWriters = dropped.ToDictionary(
                    item => item.Value,
                    item => (outputsByMemory.GetValueOrDefault(item.Key) ?? []).Select(output => output.ActivityNodeId)
                        .Concat(setTargets.Where(set => StringComparer.Ordinal.Equals(set.Id, item.Key)).Select(set => set.NodeId))
                        .Where(nodeId => !StringComparer.Ordinal.Equals(nodeId, item.Value))
                        .Distinct(StringComparer.Ordinal)
                        .Count(),
                    StringComparer.Ordinal),
                DroppedCaptures = dropped,
                DroppedVariableNames = dropped.Keys.Where(variablesById.ContainsKey).Select(id => variablesById[id][0].Name).Order(StringComparer.Ordinal).ToArray()
            };
        }
        var cyclicMemoryIds = FindCycleMemoryIds(inventory, variablesById, outputsByMemory, diagnostics, input);
        var hasScriptWrites = properties.Any(property => TryReadVariableExpression(property.Value, out _)) &&
            properties.Where(property => isScriptBody?.Invoke(property.Activity, property.PropertyName) == true)
                .Any(property => property.Expression is not { } expression ||
                    !expression.Type.Equals("Literal", StringComparison.OrdinalIgnoreCase) ||
                    expressionRewriter.ScriptMayWriteVariables(expression.Value,
                        ambient => ResolveAmbient(definition, property, outputs, nodeOrder, accessors, ambient)));

        // Spec 1242 FR-020a: whether a branch script writes variables is only known before its script is rewritten. A
        // script body is usually a literal (RunJavaScript). Only a script body can write once converted (an input expression
        // that writes is refused), and only workflow variables (a container variable write is refused), so any write is outer.
        if (plan is { BulkDispatches.Count: > 0 })
        {
            foreach (var property in properties.Where(property =>
                         isScriptBody?.Invoke(property.Activity, property.PropertyName) == true &&
                         accessors.InBulkDispatchBranch(property.Activity)))
            {
                if (property.Expression is not { } body ||
                    !body.Type.Equals("Literal", StringComparison.OrdinalIgnoreCase) ||
                    expressionRewriter.ScriptMayWriteVariables(body.Value,
                        ambient => ResolveAmbient(definition, property, outputs, nodeOrder, accessors, ambient)))
                    plan.BulkDispatchBranchScriptWrites.Add(property.Activity);
            }
        }

        foreach (var sourceProperty in properties)
        {
            var property = sourceProperty;
            var isVariableExpression = TryReadVariableExpression(property.Value, out var variableDeclaration);
            var directions = property.Occurrences.Select(occurrence => occurrence.Direction).Distinct().ToArray();
            if (directions.Contains(Elsa3PropertyDirection.Unknown))
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.UnsupportedShape,
                    $"Property '{property.PropertyName}' of this activity points at a stored value (a 'memoryReference' in the export), but the converter does not know '{property.PropertyName}' as an input or an output of this activity type. So it cannot tell whether the activity reads that value or writes it.",
                    "This usually is a property of a custom activity. In Elsa 3, take the variable off this property (give it a fixed value, or leave it empty) and run the migration again. " +
                    "When the property has to keep its variable, the converter has to learn this property first: report a converter gap with this definition.",
                    property.MemoryReferenceId is null ? property.JsonPath : $"{property.JsonPath}.memoryReference",
                    property.MemoryReferenceId));
                continue;
            }

            if (property.InputContract is not null && DropsTypedConversion(property, property.InputContract.Type))
            {
                var declared = ReadType(property.Value).Alias;
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.IncompatibleValue,
                    $"Property '{property.PropertyName}' is a script declared as '{declared}'. Elsa 3 converted its result to '{declared}', but the Elsa 4 input, of type '{property.InputContract.Type.Alias}', takes the value exactly as the script returns it.",
                    $"In Elsa 3, when the script already returns a {declared} value, change the declared type of this expression to Object (in the export: the 'typeName' of this property). " +
                    "When it returns something else, first make the script return the value in the form the activity needs, for example 'return Number(getAcmeText());' or 'return String(getAcmeTotal());', and then change the type to Object. Then run the migration again.",
                    $"{property.JsonPath}.typeName",
                    property.MemoryReferenceId));
                continue;
            }

            if ((property.Expression is not null || property.MemoryReferenceId is not null || isVariableExpression) &&
                property.InputContract is not null &&
                !ValueFits(property, property.InputContract.Type))
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.IncompatibleValue,
                    $"Property '{property.PropertyName}' is declared as type '{DeclaredTypeName(property.Value)}' in the Elsa 3 workflow, but the Elsa 4 activity takes type '{property.InputContract.Type.ToDisplayString()}' for it, and the declared type does not fit that.",
                    $"In Elsa 3, give this property a value of type '{property.InputContract.Type.ToDisplayString()}': change its declared type (in the export: the 'typeName' of this property) and, where needed, the value, the expression or the variable it reads. Then run the migration again.",
                    $"{property.JsonPath}.typeName",
                    property.MemoryReferenceId));
                continue;
            }

            if (property.DirectInput is not null)
            {
                LowerDirectInput(definition, input, property, diagnostics);
                continue;
            }

            if (!RewriteLiteral(input, ref property, diagnostics, activityTypeKeyOf?.Invoke(property.Activity))) continue;

            if (isVariableExpression &&
                variableDeclaration.ValueKind == JsonValueKind.Object &&
                variableDeclaration.TryGetProperty("id", out var droppedId) && droppedId.ValueKind == JsonValueKind.String &&
                accessors.DroppedCaptures.TryGetValue(droppedId.GetString()!, out var droppedBy))
            {
                var issue = Elsa3DroppedCaptureReads.Use(DroppedSubject(droppedId.GetString()!, variablesById), droppedBy, accessors.DroppedOtherWriters.GetValueOrDefault(droppedBy));
                diagnostics.Add(CreateDiagnostic(input, property, issue.Code, issue.Message, issue.Guidance,
                    $"{property.JsonPath}.expression.value.id", droppedId.GetString()));
                continue;
            }

            if (isVariableExpression &&
                variableDeclaration.ValueKind == JsonValueKind.Object &&
                variableDeclaration.TryGetProperty("id", out var declaredId) && declaredId.ValueKind == JsonValueKind.String &&
                accessors.WrappedResults.ContainsKey(declaredId.GetString()!) && !containerVariables.Contains(declaredId.GetString()!))
            {
                LowerWrappedBinding(definition, input, property, variablesById[declaredId.GetString()!][0], outputs, nodeOrder, accessors,
                    $"{property.JsonPath}.expression.value.id", diagnostics);
                continue;
            }

            if (isVariableExpression)
            {
                LowerVariableExpression(input, property, variableDeclaration, variablesById, containerVariables,
                    outputs, properties, inventory, plan, hasScriptWrites, diagnostics);
                continue;
            }

            if (property.Expression is not null)
            {
                if (isScriptBody?.Invoke(property.Activity, property.PropertyName) == true)
                    LowerScript(definition, input, property, outputs, nodeOrder, accessors, inputTypeOf, diagnostics);
                else
                    LowerExpression(definition, input, property, outputs, nodeOrder, accessors, diagnostics);
                continue;
            }

            if (property.MemoryReferenceId is null)
                continue;

            if (string.IsNullOrWhiteSpace(property.MemoryReferenceId))
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.UnresolvableReferenceShape,
                    $"Property '{property.PropertyName}' points at a stored value, but the pointer is empty: its 'memoryReference' in the export has no 'id'.",
                    "In Elsa 3, open the activity and select the variable this property reads or writes again, or give the property a fixed value. Then export the workflow and run the migration again.",
                    $"{property.JsonPath}.memoryReference",
                    property.MemoryReferenceId));
                continue;
            }

            var isInput = directions.Contains(Elsa3PropertyDirection.Input);
            var isOutput = directions.Contains(Elsa3PropertyDirection.Output);
            if (isOutput && !isInput)
            {
                // Spec 1245 FR-010: an ExecuteWorkflow result capture whose reads cannot be rewritten.
                if (plan?.WrappedResults.GetValueOrDefault(property.MemoryReferenceId) is { } capturing &&
                    StringComparer.Ordinal.Equals(capturing, property.ActivityNodeId) &&
                    wrappedRefusals.GetValueOrDefault(property.MemoryReferenceId) is { Count: > 0 } refusals)
                {
                    foreach (var (message, guidance) in refusals)
                        diagnostics.Add(CreateDiagnostic(input, property, Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
                            message, guidance, $"{property.JsonPath}.memoryReference", property.MemoryReferenceId));
                    continue;
                }

                LowerOutputCapture(input, property, variablesById, containerVariables, diagnostics, plan);
                continue;
            }

            if (!isInput || isOutput)
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.UnresolvableReferenceShape,
                    $"Property '{property.PropertyName}' is both an input and an output of its activity, and it points at one stored value (a 'memoryReference' in the export). Elsa 4 keeps what an activity reads apart from what it writes, so this property cannot be carried over.",
                    "In Elsa 3, let the activity read its value through one property and store its result through another: an input bound to a variable, and an output stored in a variable. For a custom activity that is a change to the activity itself. Then run the migration again.",
                    $"{property.JsonPath}.memoryReference",
                    property.MemoryReferenceId));
                continue;
            }

            if (cyclicMemoryIds.Contains(property.MemoryReferenceId))
                continue;

            if (accessors.DroppedCaptures.TryGetValue(property.MemoryReferenceId, out var capturedBy))
            {
                var issue = Elsa3DroppedCaptureReads.Use(DroppedSubject(property.MemoryReferenceId, variablesById), capturedBy, accessors.DroppedOtherWriters.GetValueOrDefault(capturedBy));
                diagnostics.Add(CreateDiagnostic(input, property, issue.Code, issue.Message, issue.Guidance,
                    $"{property.JsonPath}.memoryReference", property.MemoryReferenceId));
                continue;
            }

            // A memory slot a synthesized workflow variable stands in for is read through that variable (plan D-13).
            var variableMatches = variablesById.GetValueOrDefault(
                memoryAliases?.GetValueOrDefault(property.MemoryReferenceId) ?? property.MemoryReferenceId) ?? [];
            var producerMatches = outputsByMemory.GetValueOrDefault(property.MemoryReferenceId) ?? [];
            // A captured output writes its variable (plan D-17), so a variable read is unambiguous however many
            // activities write it; without a variable, the memory slot must have one producer.
            if (variableMatches.Length > 1 || variableMatches.Length == 0 && producerMatches.Length > 1)
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.AmbiguousReference,
                    $"Property '{property.PropertyName}' reads the stored value with id '{property.MemoryReferenceId}', and more than one thing in the workflow has that id: several variables, or several activities that store an output under it. The converter cannot tell which of them this property reads.",
                    "In Elsa 3, make the ids unique: every variable gets an id of its own, and every activity stores its output in a variable of its own. In the export these are the 'id' of each entry in a 'variables' list and the 'id' in each 'memoryReference'. Then run the migration again.",
                    $"{property.JsonPath}.memoryReference",
                    property.MemoryReferenceId));
                continue;
            }

            if (variableMatches.Length == 1 && accessors.WrappedResults.ContainsKey(variableMatches[0].Id))
            {
                LowerWrappedBinding(definition, input, property, variableMatches[0], outputs, nodeOrder, accessors,
                    $"{property.JsonPath}.memoryReference", diagnostics);
                continue;
            }

            if (variableMatches.Length == 1)
            {
                // A loop value read outside its loop is refused below for that reason first.
                var heldLoop = producerMatches.FirstOrDefault(IsLoopVariable);
                if (property.InputContract is not null && (heldLoop is null || IsCarriedValue(heldLoop, property)) &&
                    CapturedResultRefusal(properties, inventory, variableMatches[0], producerMatches, property) is { } captured)
                {
                    diagnostics.Add(CreateDiagnostic(
                        input,
                        property,
                        Elsa3ImportDiagnosticCodes.UntypedResultIntoTypedInput,
                        captured.Message,
                        captured.Guidance,
                        $"{property.JsonPath}.memoryReference",
                        property.MemoryReferenceId));
                    continue;
                }

                if (producerMatches.FirstOrDefault(IsLoopVariable) is { } loop)
                {
                    LowerLoopVariableRead(input, property, loop, diagnostics);
                    continue;
                }

                property.Activity.AdditionalProperties[property.PropertyName] = CreateArgument(
                    property.Value,
                    "Variable",
                    JsonSerializer.SerializeToElement(new
                    {
                        referenceKey = variableMatches[0].Id,
                        declaringScopeId = VariableReference.WorkflowScopeId,
                    }, JsonBaseline.Options));
                continue;
            }

            if (producerMatches.Length == 0)
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.DanglingReference,
                    $"Property '{property.PropertyName}' reads the stored value with id '{property.MemoryReferenceId}', but the workflow has no variable with that id and no activity that stores an output under it. Usually the variable was deleted after it was selected here.",
                    "In Elsa 3, open the activity and select an existing variable for this property, or give the property a fixed value, and run the migration again.",
                    $"{property.JsonPath}.memoryReference",
                    property.MemoryReferenceId));
                continue;
            }

            var producer = producerMatches[0];
            var producerContract = inventory.PropertyContracts.FirstOrDefault(contract =>
                contract.Direction == Elsa3PropertyDirection.Output &&
                contract.ActivityNodeId.Equals(producer.ActivityNodeId, StringComparison.Ordinal) &&
                contract.StablePropertyKey.Equals(producer.StablePropertyKey, StringComparison.Ordinal));
            if (property.InputContract is not null && producerContract is not null &&
                UntypedResultRefusal(properties, producer, producerContract.Type, property) is { } refusal)
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.UntypedResultIntoTypedInput,
                    refusal.Message,
                    refusal.Guidance,
                    $"{property.JsonPath}.memoryReference",
                    property.MemoryReferenceId));
                continue;
            }

            if (property.InputContract is not null && producerContract is not null &&
                !TypesMatch(producerContract.Type, property.InputContract.Type))
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.IncompatibleValue,
                    $"Property '{property.PropertyName}' takes type '{property.InputContract.Type.ToDisplayString()}', but it reads the output of another activity (stored value '{property.MemoryReferenceId}') of type '{producerContract.Type.ToDisplayString()}'. Elsa 4 does not convert one into the other here.",
                    "In Elsa 3, make the two types the same, or convert the value in between: store the other activity's output in a variable, and set this property to a JavaScript expression that reads the variable and returns the type this property takes, for example 'String(getAcmeTotal())' for a variable 'AcmeTotal'. Then run the migration again.",
                    $"{property.JsonPath}.memoryReference",
                    property.MemoryReferenceId));
                continue;
            }
            if (IsCarriedValue(producer, property))
            {
                property.Activity.AdditionalProperties[property.PropertyName] = CreateArgument(
                    property.Value,
                    "Variable",
                    JsonSerializer.SerializeToElement(new
                    {
                        declaringScopeId = producer.ActivityNodeId,
                        referenceKey = producer.StablePropertyKey,
                    }, JsonBaseline.Options));
                continue;
            }

            if (!producer.StructuralFrameId.Equals(property.StructuralFrameId, StringComparison.Ordinal))
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.CrossFrameReference,
                    $"Property '{property.PropertyName}' reads the output of an activity that sits directly inside '{producer.StructuralFrameId}', while this activity sits directly inside '{property.StructuralFrameId}' (stored value '{property.MemoryReferenceId}'). In Elsa 4 an activity reads another activity's output directly only when both sit in the same container.",
                    "In Elsa 3, store the producing activity's output in a variable that the workflow itself declares (select that variable for the output on the producing activity), bind this property to that variable, and run the migration again. A workflow variable can be read from every activity.",
                    $"{property.JsonPath}.memoryReference",
                    property.MemoryReferenceId));
                continue;
            }

            if (nodeOrder[producer.ActivityNodeId] >= nodeOrder[property.ActivityNodeId])
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.UnresolvableReferenceShape,
                    $"Property '{property.PropertyName}' reads the output of an activity (stored value '{property.MemoryReferenceId}') that the export does not list before this activity in their container, so the converter cannot hand that output over directly.",
                    "In Elsa 3, store the producing activity's output in a variable that the workflow itself declares (select that variable for the output on the producing activity), bind this property to that variable, and run the migration again. A workflow variable can be read from every activity.",
                    $"{property.JsonPath}.memoryReference",
                    property.MemoryReferenceId));
                continue;
            }

            property.Activity.AdditionalProperties[property.PropertyName] = CreateArgument(
                property.Value,
                "ActivityResult",
                JsonSerializer.SerializeToElement(new
                {
                    producerNodeId = producer.ActivityNodeId,
                    projectionKey = producer.StablePropertyKey,
                    producerScopeId = producer.StructuralFrameId,
                }, JsonBaseline.Options));
        }

        return diagnostics;
    }

    private bool RewriteLiteral(DiagnosticScope input, ref ActivityProperty property, List<Elsa3MigrationDiagnostic> diagnostics, string? activityTypeKey)
    {
        // An earlier script can have expanded this node's outcomes since CollectProperties took its snapshot.
        var current = property.Activity.AdditionalProperties[property.PropertyName];
        TryReadTypedValue(current, out var currentMemory, out var currentExpression);
        property = property with { Value = current, MemoryReferenceId = currentMemory, Expression = currentExpression };
        if (property.InputContract?.Type is not { } reference || !typeRegistry.TryGetTypeOrDefault(reference.Alias, out var elementType)) return true;
        var targetType = TypeReferenceFactory.Close(elementType, reference);
        var scalarTarget = Nullable.GetUnderlyingType(targetType) ?? targetType;
        var location = property;
        void Report(Elsa3LiteralConversion.Note note) => diagnostics.Add(CreateDiagnostic(input, location, note.Code, note.Message,
            note.Guidance, $"{location.JsonPath}.expression.value{note.Path[1..]}", null, note.Severity));
        if (!Elsa3TypedValues.TryGetExpression(property.Value, out var kind, out var literal) ||
            !(kind.Equals("Literal", StringComparison.OrdinalIgnoreCase) || kind.Equals("Object", StringComparison.OrdinalIgnoreCase)))
        {
            var scalarElement = Nullable.GetUnderlyingType(elementType) ?? elementType;
            if (scalarElement == typeof(DateTime) || scalarElement == typeof(DateTimeOffset) || scalarElement == typeof(DateOnly))
                Report(Elsa3LiteralConversion.WallClock("$"));
            return true;
        }
        var options = new Elsa3ConversionOptions { DateInterpretation = expressionRewriter.DateInterpretation, SourceTimeZone = expressionRewriter.SourceTimeZone };
        try
        {
            var conversion = ConversionForInput(targetType, property.InputContract.StablePropertyKey, activityTypeKey);
            var shape = conversion.Options.GetTypeInfo(scalarTarget).Kind;
            // Elsa 3 encodes structured contracts as document text. String-backed converters
            // such as Uri consume the string token itself, without parsing its contents as JSON.
            var structured = shape is JsonTypeInfoKind.Object or JsonTypeInfoKind.Dictionary or JsonTypeInfoKind.Enumerable;
            var encodedDocument = literal.ValueKind == JsonValueKind.String && (kind.Equals("Object", StringComparison.OrdinalIgnoreCase) || reference.CollectionKind != CollectionKind.Single ||
                structured && scalarTarget != typeof(string) &&
                scalarTarget != typeof(object) && scalarTarget != typeof(JsonElement) && !typeof(JsonNode).IsAssignableFrom(scalarTarget));
            if (scalarTarget == typeof(bool) && literal.ValueKind == JsonValueKind.String && bool.TryParse(literal.GetString(), out var boolean))
                literal = JsonSerializer.SerializeToElement(boolean, JsonBaseline.Options);
            else if (encodedDocument || literal.ValueKind == JsonValueKind.String && (scalarTarget.IsPrimitive && scalarTarget != typeof(char) || scalarTarget == typeof(decimal)))
            {
                using var document = JsonDocument.Parse(literal.GetString()!);
                literal = document.RootElement.Clone();
            }
            var notes = new List<Elsa3LiteralConversion.Note>();
            var converted = Elsa3LiteralConversion.Rewrite(literal, targetType, options, notes.Add, conversion);
            foreach (var note in notes) Report(note);
            if (notes.Any(note => note.Code == Elsa3ActivityDiagnosticCodes.LiteralDateInterpreted) &&
                diagnostics.All(note => note.Code != Elsa3ImportDiagnosticCodes.DateInterpretationApplied))
                diagnostics.Add(CreateDiagnostic(input, property, Elsa3ImportDiagnosticCodes.DateInterpretationApplied,
                    options.SourceTimeZone is null
                        ? $"The workflow's date literals were converted with {options.DateInterpretation}."
                        : $"The workflow's date literals were converted with {options.DateInterpretation}, in the configured source time zone.",
                    "Keep the same date interpretation when converting this workflow again.", property.JsonPath, null, Elsa3MigrationDiagnosticSeverity.Info));
            var rewritten = Elsa3TypedValues.WithExpression(property.Value, kind, converted, removeMemoryReference: true);
            property.Activity.AdditionalProperties[property.PropertyName] = rewritten;
            TryReadTypedValue(rewritten, out var memory, out var expression);
            property = property with { Value = rewritten, MemoryReferenceId = memory, Expression = expression };
            return true;
        }
        catch (Elsa3LiteralConversion.LiteralRefusal refusal)
        {
            diagnostics.Add(CreateDiagnostic(input, property, refusal.Code, refusal.Message, refusal.Guidance,
                $"{property.JsonPath}.expression.value{refusal.Path[1..]}"));
            return false;
        }
        catch (JsonException)
        {
            diagnostics.Add(CreateDiagnostic(input, property, Elsa3ImportDiagnosticCodes.IncompatibleValue,
                $"The fixed value of property '{property.PropertyName}' is not valid JSON. The Elsa 4 input takes a value of type '{reference.ToDisplayString()}', which is written as JSON.",
                "In Elsa 3, correct the value so that it is valid JSON of that type, and run the migration again. For example, a list is written as '[\"acme-a\", \"acme-b\"]' and an object as '{ \"name\": \"acme\" }': double quotes around every name and every text, and no comma after the last item.", $"{property.JsonPath}.expression.value"));
            return false;
        }
    }

    private JsonConversionContract ConversionForInput(Type targetType, string inputKey, string? activityTypeKey)
    {
        var member = activityTypeKey is not null && typeRegistry.TryGetTypeOrDefault(activityTypeKey, out var activityType)
            ? activityType.GetProperties(BindingFlags.Public | BindingFlags.Instance).SingleOrDefault(property => InputKey(property) == inputKey)
            : null;
        return JsonConversionContract.For(targetType, member);
    }

    private static string? InputKey(PropertyInfo property)
    {
        // Read the public attribute metadata without loading or constructing any activity.
        for (var type = property.DeclaringType; type is not null; type = type.BaseType)
        {
            var declared = type.GetProperty(property.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            var attribute = declared?.CustomAttributes.FirstOrDefault(attribute =>
                attribute.AttributeType.FullName == "Elsa.Activities.Runtime.Core.Attributes.ActivityInputAttribute");
            if (attribute is not null)
                return attribute.NamedArguments.FirstOrDefault(argument => argument.MemberName == "Key").TypedValue.Value as string ?? property.Name;
        }
        return null;
    }

    private static void LowerVariableExpression(
        DiagnosticScope input,
        ActivityProperty property,
        JsonElement declaration,
        IReadOnlyDictionary<string, Elsa3Variable[]> variablesById,
        IReadOnlySet<string> containerVariableIds,
        IReadOnlyList<Elsa3MemoryOccurrence> outputs,
        IReadOnlyList<ActivityProperty> properties,
        Elsa3MemoryReferenceInventory inventory,
        Elsa3ConversionPlan? plan,
        bool hasScriptWrites,
        List<Elsa3MigrationDiagnostic> diagnostics)
    {
        var path = $"{property.JsonPath}.expression.value.id";
        if (declaration.ValueKind != JsonValueKind.Object ||
            !declaration.TryGetProperty("id", out var idElement) ||
            idElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(idElement.GetString()))
        {
            Refuse(Elsa3ImportDiagnosticCodes.UnresolvableReferenceShape,
                $"Property '{property.PropertyName}' is set to read a variable, but no variable is selected: the variable's 'id' is missing or empty in the export.",
                "In Elsa 3, open the activity and select the variable for this property again, and run the migration again.");
            return;
        }

        var id = idElement.GetString()!;
        for (var parent = plan?.Find(property.Activity)?.Parent; parent is not null; parent = plan!.Find(parent)?.Parent)
        {
            var ancestor = plan!.Find(parent)!;
            var matches = ancestor.Variables.Select(variable => variable.Definition).Where(variable => StringComparer.Ordinal.Equals(variable.ReferenceKey, id)).ToArray();
            if (matches.Length > 1)
            {
                Refuse(Elsa3ImportDiagnosticCodes.AmbiguousReference,
                    $"Property '{property.PropertyName}' reads the variable with id '{id}', and a container around this activity declares more than one variable with that id. The converter cannot tell which of them is meant.",
                    "In Elsa 3, remove the duplicate, or give each variable an id of its own (in the export: the 'id' of each entry in the container's 'variables' list), and select the right variable for this property again. Then run the migration again.", id);
                return;
            }
            if (matches.Length == 1)
            {
                if (!CheckVariableType(matches[0].Type))
                    return;
                Bind(Elsa3ConversionDiagnostics.NodeId(parent), id);
                return;
            }
        }

        // The normalized definition also contains generated projection state. Only an Elsa 3 declaration can satisfy
        // an object-valued Variable expression; bare memory references keep their separate generated aliases.
        var workflowMatches = (variablesById.GetValueOrDefault(id) ?? [])
            .Where(variable => plan is null || plan.WorkflowVariableTypes.ContainsKey(variable)).ToArray();
        if (workflowMatches.Length > 1)
        {
            Refuse(Elsa3ImportDiagnosticCodes.AmbiguousReference,
                $"Property '{property.PropertyName}' reads the variable with id '{id}', and the workflow declares more than one variable with that id. The converter cannot tell which of them is meant.",
                "In Elsa 3, remove the duplicate, or give each variable an id of its own (in the export: the 'id' of each entry in the workflow's 'variables' list), and select the right variable for this property again. Then run the migration again.", id);
            return;
        }
        if (workflowMatches.Length == 1)
        {
            var producers = outputs.Where(output => StringComparer.Ordinal.Equals(output.MemoryReferenceId, id)).ToArray();
            var loop = producers.FirstOrDefault(IsLoopVariable);
            var hasExplicitWrite = plan?.Nodes.Values.Any(node => node.Intrinsic?.Variable is { IsWorkflowScope: true } reference &&
                StringComparer.Ordinal.Equals(reference.ReferenceKey, id)) == true;
            if (loop is not null && (producers.Length > 1 || hasExplicitWrite || hasScriptWrites))
            {
                Refuse(Elsa3ImportDiagnosticCodes.AmbiguousReference,
                    $"Property '{property.PropertyName}' reads the variable with id '{id}'. A loop fills that variable with its current value, and something else in the workflow may write it too (another activity's output, a Set Variable or a script). Elsa 4 keeps a loop's current value in the loop itself and not in a workflow variable, so the converter cannot tell which value this read has to get.",
                    "In Elsa 3, give the loop a variable that nothing else writes, and use another variable for the other writes. Where a later step needs the loop's value, copy it into that other variable with a Set Variable inside the loop's body. Then run the migration again.", id);
                return;
            }
            if (property.InputContract is not null && (loop is null || IsCarriedValue(loop, property)) &&
                CapturedResultRefusal(properties, inventory, workflowMatches[0], producers, property) is { } captured)
            {
                Refuse(Elsa3ImportDiagnosticCodes.UntypedResultIntoTypedInput, captured.Message, captured.Guidance, id);
                return;
            }
            if (loop is not null)
                LowerLoopVariableRead(input, property with { MemoryReferenceId = id }, loop, diagnostics, path);
            else
            {
                if (plan?.WorkflowVariableTypes.GetValueOrDefault(workflowMatches[0]) is { } variableType &&
                    !CheckVariableType(variableType, !hasExplicitWrite && !hasScriptWrites && CapturedKindsFit(producers)))
                    return;
                Bind(VariableReference.WorkflowScopeId, id);
            }
            return;
        }

        Refuse(containerVariableIds.Contains(id) ? Elsa3ImportDiagnosticCodes.CrossFrameReference : Elsa3ImportDiagnosticCodes.DanglingReference,
            $"Property '{property.PropertyName}' reads the variable with id '{id}', but neither the workflow nor a container around this activity declares it. The variable was deleted, or it belongs to a container this activity is not inside.",
            "In Elsa 3, select a variable this activity can see, or move the variable's declaration to the workflow so that every activity can see it, and run the migration again.", id);
        return;

        void Bind(string scope, string key) =>
            property.Activity.AdditionalProperties[property.PropertyName] = CreateArgument(property.Value, "Variable",
                JsonSerializer.SerializeToElement(new { referenceKey = key, declaringScopeId = scope }, JsonBaseline.Options));

        void Refuse(string code, string message, string guidance, string? id = null) =>
            diagnostics.Add(CreateDiagnostic(input, property, code, message, guidance, path, id));

        bool CheckVariableType(TypeReference variableType, bool capturedKindChecked = false)
        {
            if (property.InputContract?.Type is not { } target || VariableTypeFits(variableType, target, capturedKindChecked))
                return true;
            Refuse(Elsa3ImportDiagnosticCodes.IncompatibleValue,
                $"Input '{property.PropertyName}' takes type '{target.Alias}', but it is bound to a variable of type '{variableType.Alias}' (variable id '{id}'). A value of that type does not fit this input.",
                "In Elsa 3, bind this input to a variable of the input's type, or set the input to a JavaScript expression that reads the variable and returns the type the input takes, for example 'String(getAcmeTotal())' for a variable 'AcmeTotal'. Then run the migration again.", id);
            return false;
        }

        bool CapturedKindsFit(IReadOnlyList<Elsa3MemoryOccurrence> producers)
        {
            if (producers.Count == 0 || property.InputContract?.Type is not { } target)
                return false;
            // A compatible future or conditional capture says nothing about the value this read will see.
            return producers.Any(IsPriorSequenceCapture) && producers.All(producer =>
            {
                var contract = inventory.PropertyContracts.FirstOrDefault(contract =>
                    contract.Direction == Elsa3PropertyDirection.Output &&
                    contract.ActivityNodeId.Equals(producer.ActivityNodeId, StringComparison.Ordinal) &&
                    contract.StablePropertyKey.Equals(producer.StablePropertyKey, StringComparison.Ordinal));
                if (contract is null)
                    return false;
                if (!IsUntyped(contract.Type, SimpleName(contract.Type.Alias)))
                    return VariableTypeFits(contract.Type, target, false);
                return target.CollectionKind == CollectionKind.Single &&
                       Elsa3ScriptResultKinds.ScalarTarget(SimpleName(target.Alias)) is not null &&
                       ResultRefusal(properties, producer, property) is null;
            });
        }

        bool IsPriorSequenceCapture(Elsa3MemoryOccurrence producer)
        {
            var node = plan?.Nodes.Keys.FirstOrDefault(node =>
                StringComparer.Ordinal.Equals(Elsa3ConversionDiagnostics.NodeId(node), producer.ActivityNodeId));
            if (node is null || plan!.Find(node)?.Parent is not { Activities: { } children } sequence ||
                plan.Find(sequence)?.Resolved?.ActivityTypeKey != "Elsa.Sequence")
                return false;
            var producerIndex = children.IndexOf(node);
            if (producerIndex < 0)
                return false;
            for (var branch = property.Activity; plan.Find(branch)?.Parent is { } parent; branch = parent)
                if (ReferenceEquals(parent, sequence))
                    return children.IndexOf(branch) > producerIndex;
            return false;
        }
    }

    // A variable read carries its existing JSON envelope, without the literal/script path's text conversion.
    private static bool VariableTypeFits(TypeReference value, TypeReference target, bool capturedKindChecked)
    {
        var sourceName = SimpleName(value.Alias);
        var targetName = SimpleName(target.Alias);
        if (IsUntyped(target, targetName))
            return true;
        if (value.CollectionKind != target.CollectionKind)
            return false;
        if (IsUntypedName(targetName) || sourceName.Equals(targetName, StringComparison.OrdinalIgnoreCase) && ElementsMatch(value.Element, target.Element))
            return true;
        if (value.CollectionKind != CollectionKind.Single)
            return false;
        if (capturedKindChecked && IsUntyped(value, sourceName))
            return true;
        return sourceName switch
        {
            "Byte" or "Int16" => targetName is "Int32" or "Int64" or "Decimal",
            "Int32" => targetName is "Int64" or "Decimal",
            "Int64" => targetName == "Decimal",
            _ => false
        };
    }

    private static bool TryReadVariableExpression(JsonElement value, out JsonElement declaration)
    {
        declaration = default;
        if (value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("expression", out var expression) ||
            expression.ValueKind != JsonValueKind.Object ||
            !expression.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String ||
            !StringComparer.OrdinalIgnoreCase.Equals(type.GetString(), "Variable"))
            return false;

        expression.TryGetProperty("value", out declaration);
        return true;
    }

    private void LowerExpression(
        Elsa3WorkflowDefinition definition,
        DiagnosticScope input,
        ActivityProperty property,
        IReadOnlyList<Elsa3MemoryOccurrence> outputs,
        IReadOnlyDictionary<string, int> nodeOrder,
        AccessorScope accessors,
        List<Elsa3MigrationDiagnostic> diagnostics)
    {
        var expression = property.Expression!;
        // Literal, Object and Secret values are data, not code: they carry no Elsa 3 reads to rewrite. A Secret value is
        // judged by the credential-literal rule as it stands.
        if (expression.Type.Equals("Literal", StringComparison.OrdinalIgnoreCase) ||
            expression.Type.Equals("Object", StringComparison.OrdinalIgnoreCase) ||
            expression.Type.Equals("Secret", StringComparison.OrdinalIgnoreCase))
        {
            // The current value, not the one collected before lowering began: a script's setOutcome conversion may
            // already have declared its outcomes on this node's possible outcomes (DeclareScriptOutcomes).
            property.Activity.AdditionalProperties[property.PropertyName] = StripMemoryReference(property.Activity.AdditionalProperties[property.PropertyName]);
            return;
        }

        if (TypedSetTarget(property, accessors) is { } setTarget && !IsLiquidIntoString(property, setTarget))
        {
            var (message, guidance) = TypedSetFromExpression(property, setTarget, accessors.SetVariableNames.GetValueOrDefault(property.Activity) ?? "?");
            diagnostics.Add(CreateDiagnostic(input, property, Elsa3ImportDiagnosticCodes.SetVariableTypedFromExpression, message, guidance, property.JsonPath));
            return;
        }

        var resultType = ExpressionResultType(property, accessors);
        var rewrite = expressionRewriter.Rewrite(
            expression.Type,
            expression.Value,
            resultType,
            ambient => ResolveAmbient(definition, property, outputs, nodeOrder, accessors, ambient));

        if (!rewrite.Succeeded)
        {
            foreach (var issue in rewrite.Issues)
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    issue.Code,
                    issue.Message,
                    issue.Guidance,
                    $"{property.JsonPath}.expression.value",
                    metadata: issue.Metadata));
            }
            return;
        }

        property.Activity.AdditionalProperties[property.PropertyName] = CreateArgument(
            property.Value,
            rewrite.Definition!.Language,
            JsonSerializer.SerializeToElement(rewrite.Definition, JsonBaseline.Options));
        AddConversionNotes(input, property, rewrite, diagnostics);

        // Spec 1222 FR-031: a computed read is served by the Elsa 4 run-time lookup, nearest scope first. Where a name
        // is declared both on the workflow and by an enclosing container, that lookup reads the container's.
        if (rewrite.HasComputedVariableRead && accessors.WrappedVariableNames.Count > 0)
        {
            var issue = Elsa3WrappedResultReads.ComputedRead(accessors.WrappedVariableNames);
            diagnostics.Add(CreateDiagnostic(input, property, issue.Code, issue.Message, issue.Guidance, $"{property.JsonPath}.expression.value"));
            return;
        }
        if (rewrite.HasComputedVariableRead && accessors.DroppedVariableNames.Count > 0)
        {
            var issue = Elsa3DroppedCaptureReads.ComputedRead(accessors.DroppedVariableNames);
            diagnostics.Add(CreateDiagnostic(input, property, issue.Code, issue.Message, issue.Guidance, $"{property.JsonPath}.expression.value"));
            return;
        }

        if (rewrite.HasComputedVariableRead)
        {
            // A loop's current value lives in an Elsa 3 variable that Elsa 4 never writes (its loops expose currentItem
            // and index instead), so a computed name reaching that variable would read null where Elsa 3 read the value.
            var loopHeld = definition.Variables
                .Where(variable => outputs.Any(output => IsLoopVariable(output) &&
                                                         output.MemoryReferenceId.Equals(variable.Id, StringComparison.Ordinal)))
                .Select(variable => variable.Name)
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (loopHeld.Length > 0)
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.ResolutionDiffers,
                    $"JavaScript reads variables by a computed name, and {string.Join(", ", loopHeld.Select(name => $"'{name}'"))} holds a loop's current value, which Elsa 4 does not write into that variable.",
                    "Read the loop's current value by its literal name (getVariable('name')) in the Elsa 3 workflow, so it converts to the loop's own value, before import.",
                    $"{property.JsonPath}.expression.value"));
                return;
            }

            if (RefusedComputedPassRead(input, property, accessors, diagnostics))
                return;

            // A computed name inside a loop body can also reach the loop's own values, which Elsa 3 did not expose.
            var loopValues = accessors.AncestorScopeNames(property.Activity)
                .Select(scope => scope.Name)
                .Where(Elsa3LoopVariableReferencesRewrite.LoopVariableKeys.Contains)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (loopValues.Length > 0)
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.ShadowedCandidate,
                    $"JavaScript reads variables by a computed name inside a loop, so in Elsa 4 it can also read the loop's {string.Join(", ", loopValues.Select(name => $"'{name}'"))}, which Elsa 3 did not expose by that name.",
                    "No action is needed when the script never builds one of these names. Example: getVariable('Acme' + kind) is safe as long as no name it builds is one of them. Otherwise rename the Elsa 3 variable the script means and run the migration again.",
                    $"{property.JsonPath}.expression.value",
                    null,
                    Elsa3MigrationDiagnosticSeverity.Warning));
            }

            var containerNames = accessors.AncestorScopeNames(property.Activity).Select(scope => scope.Name);
            var shadowed = definition.Variables
                .Select(variable => variable.Name)
                .Concat(containerNames)
                .GroupBy(name => name, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (shadowed.Length > 0)
            {
                diagnostics.Add(CreateDiagnostic(
                    input,
                    property,
                    Elsa3ImportDiagnosticCodes.ShadowedCandidate,
                    $"JavaScript reads variables by a computed name, and {string.Join(", ", shadowed.Select(name => $"'{name}'"))} is declared in more than one visible scope; Elsa 4 reads the nearest declaration.",
                    "No action is needed when the script means the variable declared closest to it. Otherwise give the two variables different names in Elsa 3 and run the migration again. Example: a workflow variable 'AcmeTotal' and a variable 'AcmeTotal' on a Sequence around the script: the script reads the Sequence's.",
                    $"{property.JsonPath}.expression.value",
                    null,
                    Elsa3MigrationDiagnosticSeverity.Warning));
            }
        }
    }

    private static void LowerDirectInput(
        Elsa3WorkflowDefinition definition,
        DiagnosticScope input,
        ActivityProperty property,
        List<Elsa3MigrationDiagnostic> diagnostics)
    {
        var binding = property.DirectInput!;
        if (binding.Name is null)
        {
            diagnostics.Add(CreateDiagnostic(
                input,
                property,
                Elsa3ImportDiagnosticCodes.UnresolvableReferenceShape,
                $"Property '{property.PropertyName}' is set to read a workflow input, but no input is selected: the input's name is missing or empty in the export.",
                "In Elsa 3, open the activity and select the workflow input for this property again, and run the migration again.",
                $"{property.JsonPath}.expression.value"));
            return;
        }

        var matches = definition.Inputs
            .Where(workflowInput => string.Equals(workflowInput.Name, binding.Name, StringComparison.Ordinal))
            .ToArray();
        if (matches.Length != 1)
        {
            var ambiguous = matches.Length > 1;
            diagnostics.Add(CreateDiagnostic(
                input,
                property,
                ambiguous ? Elsa3ImportDiagnosticCodes.AmbiguousReference : Elsa3ImportDiagnosticCodes.DanglingReference,
                ambiguous
                    ? $"Input '{binding.Name}' is declared more than once by this Elsa 3 workflow."
                    : $"Input '{binding.Name}' is not declared by this Elsa 3 workflow.",
                ambiguous
                    ? "Give every Elsa 3 workflow input a unique name before import."
                    : "In Elsa 3, add the input to the workflow's inputs, or select an existing input for this property, and run the migration again.",
                $"{property.JsonPath}.expression.value"));
            return;
        }

        property.Activity.AdditionalProperties[property.PropertyName] = CreateArgument(
            property.Value,
            "Input",
            JsonSerializer.SerializeToElement(new { referenceKey = matches[0].Name }));
    }

    /// <summary>
    /// An output captured into a variable (plan D-17). Elsa 3 output targets are variables; Elsa 4 captures a leaf
    /// result into a workflow-scope variable through a <c>Variable</c> output binding. A capture into a container-scope
    /// variable cannot be expressed; a loop's current value has no Elsa 4 output (its readers bind to the loop
    /// variable, and a warning says that the captured variable keeps no last value, #6932); a memory slot that is no declared variable is read through the producer's result.
    /// </summary>
    private static void LowerOutputCapture(
        DiagnosticScope input,
        ActivityProperty property,
        IReadOnlyDictionary<string, Elsa3Variable[]> variablesById,
        IReadOnlySet<string> containerVariableIds,
        List<Elsa3MigrationDiagnostic> diagnostics,
        Elsa3ConversionPlan? plan)
    {
        var memoryId = property.MemoryReferenceId!;
        var isLoopVariable = property.Occurrences.Any(IsLoopVariable);
        if (!isLoopVariable && variablesById.ContainsKey(memoryId))
        {
            if (CaptureIntoAnotherType(plan, property, variablesById[memoryId][0]) is { } refusal)
            {
                diagnostics.Add(CreateDiagnostic(input, property, Elsa3ImportDiagnosticCodes.CaptureIntoAnotherType,
                    refusal.Message, refusal.Guidance, $"{property.JsonPath}.memoryReference", memoryId));
                return;
            }

            // A conversion the member pass chose (spec 1250: ParsedContent as JSON) rides on the value into the binding.
            property.Activity.AdditionalProperties[property.PropertyName] = CreateArgument(
                property.Value,
                "Variable",
                JsonSerializer.SerializeToElement(new
                {
                    referenceKey = memoryId,
                    declaringScopeId = VariableReference.WorkflowScopeId,
                }, JsonBaseline.Options));
            return;
        }

        if (!isLoopVariable && containerVariableIds.Contains(memoryId))
        {
            diagnostics.Add(CreateDiagnostic(
                input,
                property,
                Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
                $"Output '{property.PropertyName}' is captured into container variable '{memoryId}': a variable declared on an activity inside the workflow (for example a Sequence or a Flowchart) and not on the workflow itself. Elsa 4 captures outputs into workflow variables only.",
                "In Elsa 3, move the variable's declaration from the container to the workflow: add it to the workflow's variables, select it again as the variable of this output, and remove it from the container. Check that the workflow has no other variable of that name. Then run the migration again.",
                $"{property.JsonPath}.memoryReference",
                memoryId));
            return;
        }

        if (isLoopVariable && variablesById.TryGetValue(memoryId, out var held))
            diagnostics.Add(CreateDiagnostic(
                input,
                property,
                Elsa3ActivityDiagnosticCodes.LoopValueNotKept,
                $"This loop stores its current value in variable '{held[0].Name}'. In Elsa 3 the variable kept the last pass's value after the loop. Elsa 4 keeps the value in the loop itself: steps inside the loop read it, and the variable stays as it was.",
                "No action is needed when nothing looks at the variable after the loop: the conversion refuses a step that does. " +
                "To see the last value in the finished run, add a second variable in Elsa 3, copy the loop's value into it with a Set Variable inside the loop's body, and run the migration again.",
                $"{property.JsonPath}.memoryReference",
                memoryId,
                Elsa3MigrationDiagnosticSeverity.Warning));

        property.Activity.AdditionalProperties.Remove(property.PropertyName);
    }

    /// <summary>
    /// An output captured into a variable of another type. Elsa 3 stored the value as the output gave it (a capture
    /// parses to the output's own type) and converted it to the variable's type only when the workflow was loaded
    /// again after a suspension, so a reader saw one form or the other. Elsa 4 would have to pick one, which is a
    /// decision hidden from the author, so the capture is refused at the step with the change to make in Elsa 3. Nothing is
    /// refused where nothing is converted: the same type (whether the value may be absent is not part of the type:
    /// <c>Int32?</c> into <c>Int32</c>), a variable that holds any value (Object), or a capture whose conversion the
    /// member pass already chose (spec 1250: ParsedContent as JSON). A capture whose Elsa 4 output is not known here is
    /// left as it is.
    /// </summary>
    private static (string Message, string Guidance)? CaptureIntoAnotherType(Elsa3ConversionPlan? plan, ActivityProperty property, Elsa3Variable variable)
    {
        if (plan is null || Elsa3TypedValues.TryGetMarker(property.Value, Elsa3TypedValues.ConversionMarker, out _) ||
            !plan.WorkflowVariableTypes.TryGetValue(variable, out var target) ||
            plan.Find(property.Activity)?.Resolved?.Outputs.FirstOrDefault(output =>
                StringComparer.OrdinalIgnoreCase.Equals(output.ReferenceKey, property.PropertyName)) is not { } output)
            return null;

        var source = output.Type;
        // A list and an array of the same element are the same value (a JSON array), and a collection of Object holds
        // any collection's items.
        if (IsUntyped(target, SimpleName(target.Alias)) ||
            KindsMatch(source.CollectionKind, target.CollectionKind) &&
            (IsUntypedName(SimpleName(target.Alias)) ||
             StringComparer.OrdinalIgnoreCase.Equals(SimpleName(source.Alias).TrimEnd('?'), SimpleName(target.Alias).TrimEnd('?'))))
            return null;

        var from = Describe(source);
        var to = Describe(target);
        return (
            $"Output '{output.ReferenceKey}' of type {from} is captured into variable '{variable.Name}' of type {to}. Elsa 3 stored the value as the activity gave it and converted it to {to} only later: when the workflow was loaded again after it had suspended, or once a JavaScript expression that uses 'variables.{variable.Name}' had run. So a reader got one form or the other. " +
            $"Elsa 4 does not convert on a capture: an output is stored in a variable of its own type or of type Object.",
            $"In Elsa 3, change the type of variable '{variable.Name}' from {to} to {(IsUntyped(source, SimpleName(source.Alias)) ? "Object" : $"{from} (the output's type) or to Object")} and run the migration again; the activity and its capture stay as they are. " +
            "When you change the exported JSON by hand and not in the designer: the type is the 'typeName' of the variable in the workflow's 'variables' list, and every Set Variable activity that writes the variable holds a copy of it in its own 'variable' object; change both. " +
                        "Before: variable 'AcmeResult' of type String captures the result of a Run JavaScript activity (type Object) that returns 'acmeOrder.total' (in Elsa 3 the variable held the number 12.5, and the text '12.5' once the workflow had suspended and resumed). " +
            "After: variable 'AcmeResult' of type Object captures the same result (the variable holds the number 12.5, before and after a suspension). " +
            $"Check {CheckCount(to)} things, because the variable now always holds the output as the activity gives it, in Elsa 3 as well. First, what the activity gives: when that already is a {to} value, nothing changes. " +
            $"When it is something else and a reader needs the {to} form, make it where it is read or where it is produced, for example 'String(getAcmeResult())' in the reading script or 'return String(acmeOrder.total);' in the script that produces it. " +
            $"Second, every reader of '{variable.Name}' (scripts, activity inputs, workflow outputs): each must work with the value as the activity gives it. An activity input of type String, number or Boolean that is bound straight to the variable has to read it through a JavaScript expression that makes that type, for example 'String(getAcmeResult())'; the migration reports such an input when it finds one." +
            TypedDefaultCheck(variable.Name, to));

        // The name an Elsa 3 author knows the type by: Object for every type that holds any value.
        static string Describe(TypeReference type)
        {
            var name = IsUntypedName(SimpleName(type.Alias)) ? "Object" : SimpleName(type.Alias);
            return type.CollectionKind switch
            {
                CollectionKind.Single => name,
                CollectionKind.Array => $"{name}[]",
                _ => $"List<{name}>"
            };
        }
    }

    /// <summary>
    /// A read of a workflow variable a loop captures its current value into (plan D-17): inside the loop body it is
    /// the loop's scoped variable; outside, nothing writes it in Elsa 4.
    /// </summary>
    private static void LowerLoopVariableRead(
        DiagnosticScope input,
        ActivityProperty property,
        Elsa3MemoryOccurrence loop,
        List<Elsa3MigrationDiagnostic> diagnostics,
        string? diagnosticPath = null)
    {
        if (IsCarriedValue(loop, property))
        {
            property.Activity.AdditionalProperties[property.PropertyName] = CreateArgument(
                property.Value,
                "Variable",
                JsonSerializer.SerializeToElement(new
                {
                    declaringScopeId = loop.ActivityNodeId,
                    referenceKey = loop.StablePropertyKey,
                }, JsonBaseline.Options));
            return;
        }

        diagnostics.Add(CreateDiagnostic(
            input,
            property,
            Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
            $"Variable '{property.MemoryReferenceId}' holds loop '{loop.ActivityNodeId}''s current value, which Elsa 4 keeps only inside the loop body. This activity reads it outside that loop.",
            "In Elsa 3, read the value inside the loop's body. When a step outside the loop needs it, add a second variable, copy the loop's value into it with a Set Variable inside the loop's body, and read that second variable here. Then run the migration again.",
            diagnosticPath ?? $"{property.JsonPath}.memoryReference",
            property.MemoryReferenceId));
    }

    /// <summary>
    /// A converted expression's behaviour warnings (spec 1223 FR-009, FR-022), and, once per workflow, the date
    /// interpretation that decided how its scripts converted (FR-034).
    /// </summary>
    private void AddConversionNotes(
        DiagnosticScope input,
        ActivityProperty property,
        Elsa3ExpressionRewriteResult rewrite,
        List<Elsa3MigrationDiagnostic> diagnostics)
    {
        foreach (var warning in rewrite.Warnings)
        {
            diagnostics.Add(CreateDiagnostic(input, property, warning.Code, warning.Message, warning.Guidance,
                $"{property.JsonPath}.expression.value", null, Elsa3MigrationDiagnosticSeverity.Warning, warning.Metadata));
        }

        // Every workflow whose JavaScript was converted under an interpretation that assumes something records it once;
        // under Refuse nothing is assumed, and zone-dependent usage was refused instead.
        var interpretation = expressionRewriter.DateInterpretation;
        if (interpretation == Elsa3DateInterpretation.Refuse ||
            rewrite.Definition?.Language.Equals("JavaScript", StringComparison.OrdinalIgnoreCase) != true ||
            diagnostics.Any(diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DateInterpretationApplied))
            return;

        diagnostics.Add(CreateDiagnostic(input, property, Elsa3ImportDiagnosticCodes.DateInterpretationApplied,
            interpretation == Elsa3DateInterpretation.SourceTimeZone
                ? "The workflow's scripts were converted with the date interpretation SourceTimeZone: each use of Elsa 3 local time names the configured source time zone in the converted code."
                : $"The workflow's scripts were converted with the date interpretation {interpretation}.",
            "Keep the same date interpretation when this workflow is converted again.",
            $"{property.JsonPath}.expression.value", null, Elsa3MigrationDiagnosticSeverity.Info));
    }

    private static bool IsLoopVariable(Elsa3MemoryOccurrence occurrence) =>
        occurrence.Direction == Elsa3PropertyDirection.Output &&
        Elsa3LoopVariableReferencesRewrite.LoopVariableKeys.Contains(occurrence.StablePropertyKey);

    /// <summary>The Elsa 4 RunJavaScript input that carries the values a converted script reads.</summary>
    internal const string ScriptArgumentsKey = "arguments";

    /// <summary>
    /// A RunJavaScript body (plan D-16). Elsa 3 stores it as a literal and runs it with its host functions; Elsa 4 runs
    /// it as a function body. The body is rewritten in script mode: its variable reads become <c>variables.&lt;name&gt;</c>,
    /// read over the step's variable session and pinned at publish from the script itself (spec 1222 FR-026a, FR-033);
    /// its other reads (inputs, activity results, metadata) become <c>args.&lt;name&gt;</c>, bound by an
    /// <c>arguments</c> object expression; and its completion value is returned.
    /// The <c>arguments</c> expression declares the type of the activity's own <c>arguments</c> input, because
    /// publication requires the two to match exactly (#3287: Elsa 4's <c>RunJavaScript.Arguments</c> is a
    /// <c>JsonElement</c>). Without a known contract it declares <c>Object</c>.
    /// </summary>
    private void LowerScript(
        Elsa3WorkflowDefinition definition,
        DiagnosticScope input,
        ActivityProperty property,
        IReadOnlyList<Elsa3MemoryOccurrence> outputs,
        IReadOnlyDictionary<string, int> nodeOrder,
        AccessorScope accessors,
        Func<Elsa3Activity, string, TypeReference?>? inputTypeOf,
        List<Elsa3MigrationDiagnostic> diagnostics)
    {
        var expression = property.Expression!;
        if (!expression.Type.Equals("Literal", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(expression.Value))
        {
            LowerExpression(definition, input, property, outputs, nodeOrder, accessors, diagnostics);
            return;
        }

        // Spec 1241 FR-010a: Elsa 3 declared a reusable workflow's inputs as variables too, so a name a variable and an input
        // share named two variables there. In such a workflow a script is refused rather than guessed (VF-IMP-002) when its
        // source mentions that name in any letter case, or when the write analysis finds it may write variables other than
        // through a generated setter (setVariable, a member change, a helper, a computed name, dynamic code).
        if (accessors.IsReusable && SharedVariableInputNames(definition) is { Count: > 0 } sharedNames)
        {
            var mentioned = sharedNames.FirstOrDefault(name => expression.Value.Contains(name, StringComparison.OrdinalIgnoreCase));
            if (mentioned is not null ||
                expressionRewriter.ScriptMayWriteVariables(expression.Value, ambient => ResolveAmbient(definition, property, outputs, nodeOrder, accessors, ambient)))
            {
                var shared = mentioned ?? sharedNames[0];
                diagnostics.Add(CreateDiagnostic(input, property, Elsa3ImportDiagnosticCodes.AmbiguousReference,
                    $"This reusable workflow has both a variable and an input named '{shared}', and the script uses that name or may write variables; Elsa 3 declared the input as a variable too, so the script could reach either.",
                    $"Rename the variable or the input '{shared}' in the Elsa 3 workflow before import.",
                    $"{property.JsonPath}.expression.value"));
                return;
            }
        }

        var possibleOutcomes = PossibleOutcomesKey(property.Activity);
        var rewrite = expressionRewriter.Rewrite(
            "JavaScript",
            expression.Value,
            new TypeReference(TypeAliasConvention.AnyAlias),
            ambient => ResolveAmbient(definition, property, outputs, nodeOrder, accessors, ambient),
            Elsa3JavaScriptMode.Script,
            new Elsa3ScriptOutcomeContext(possibleOutcomes is null ? [] : PossibleOutcomeItems(property.Activity.AdditionalProperties[possibleOutcomes])),
            reusableWorkflow: accessors.IsReusable);
        if (!rewrite.Succeeded)
        {
            foreach (var issue in rewrite.Issues)
                diagnostics.Add(CreateDiagnostic(input, property, issue.Code, issue.Message, issue.Guidance, $"{property.JsonPath}.expression.value", metadata: issue.Metadata));
            return;
        }

        if (rewrite.HasComputedVariableRead && accessors.WrappedVariableNames.Count > 0)
        {
            var issue = Elsa3WrappedResultReads.ComputedRead(accessors.WrappedVariableNames);
            diagnostics.Add(CreateDiagnostic(input, property, issue.Code, issue.Message, issue.Guidance, $"{property.JsonPath}.expression.value"));
            return;
        }
        if (rewrite.HasComputedVariableRead && accessors.DroppedVariableNames.Count > 0)
        {
            var issue = Elsa3DroppedCaptureReads.ComputedRead(accessors.DroppedVariableNames);
            diagnostics.Add(CreateDiagnostic(input, property, issue.Code, issue.Message, issue.Guidance, $"{property.JsonPath}.expression.value"));
            return;
        }
        if (rewrite.HasComputedVariableRead && RefusedComputedPassRead(input, property, accessors, diagnostics))
            return;

        var resultCaptured = outputs.Any(output => output.ActivityNodeId.Equals(property.ActivityNodeId, StringComparison.Ordinal));
        if (rewrite.CompletionValueLost && resultCaptured)
        {
            diagnostics.Add(CreateDiagnostic(
                input,
                property,
                Elsa3ImportDiagnosticCodes.DynamicAccessor,
                "This script's result is stored in a variable, but the script can end without returning a value: its last statement (an if, a loop or a declaration, for example) is neither a value nor a return that always runs. Elsa 3 took the value of the last statement that ran as the result; Elsa 4 takes only what the script returns.",
                "In Elsa 3, end the script with a return of the value it has to give, and run the migration again. " +
                "Before: 'if (getAcmePaid()) { \"Paid\" } else { \"Open\" }'. After: 'if (getAcmePaid()) { return \"Paid\"; } else { return \"Open\"; }'. " +
                "Check what the variable got in Elsa 3 on each path through the script (the value of the last expression statement that ran, or nothing) and return exactly that.",
                $"{property.JsonPath}.expression.value"));
            return;
        }

        var definitionResult = rewrite.Definition!;
        property.Activity.AdditionalProperties[property.PropertyName] = StripMemoryReference(
            Elsa3Literal(property.Value, definitionResult.Source));
        AddConversionNotes(input, property, rewrite, diagnostics);
        var effectiveOutcomes = rewrite.ScriptOutcomes is { } selected
            ? selected.LiteralOutcomes.Concat(selected.CatchAll is null ? []
                : possibleOutcomes is null ? [] : PossibleOutcomeItems(property.Activity.AdditionalProperties[possibleOutcomes]) ?? [])
                .Distinct(StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();
        var invalidDone = rewrite.ScriptOutcomes is { } selection && (selection.HasInvalidLiteralSelection
            || selection.HasComputedSelectionSet && effectiveOutcomes.Contains("Done", StringComparer.Ordinal));
        accessors.ObserveScriptOutcomes?.Invoke(property.Activity, effectiveOutcomes, invalidDone, rewrite.MayAccessNativeCompletion);
        if (rewrite.ScriptOutcomes is { } scriptOutcomes)
            DeclareScriptOutcomes(input, property, possibleOutcomes, scriptOutcomes, diagnostics);
        // The body's variable reads are not arguments: it reads them itself.
        var argumentParameters = definitionResult.Parameters
            .Where(parameter => !parameter.Key.StartsWith(ExpressionParameterSurfaces.VariablesKeyPrefix, StringComparison.Ordinal))
            .ToDictionary(parameter => parameter.Key, parameter => parameter.Value, StringComparer.Ordinal);
        if (argumentParameters.Count == 0)
            return;

        var members = argumentParameters.Keys
            .Order(StringComparer.Ordinal)
            .Select(name => $"{JsonSerializer.Serialize(name, JsonBaseline.Options)}: {ArgumentAccess(name)}");
        var argumentsType = inputTypeOf?.Invoke(property.Activity, ScriptArgumentsKey) ?? new TypeReference(TypeAliasConvention.AnyAlias);
        var arguments = new ExpressionDefinition(
            "JavaScript",
            $"({{ {string.Join(", ", members)} }})",
            argumentsType,
            argumentParameters,
            JsonSerializer.SerializeToElement(new { }, JsonBaseline.Options),
            ExpressionCapabilityProfiles.BindingReadonlyV1);
        property.Activity.AdditionalProperties[ScriptArgumentsKey] = JsonSerializer.SerializeToElement(new JsonObject
        {
            ["typeName"] = argumentsType.Alias,
            ["expression"] = new JsonObject
            {
                ["type"] = "JavaScript",
                ["value"] = JsonNode.Parse(JsonSerializer.Serialize(arguments, options: JsonBaseline.Options)),
            },
        }, options: JsonBaseline.Options);
    }

    private const string PossibleOutcomesName = "PossibleOutcomes";

    private static string? PossibleOutcomesKey(Elsa3Activity activity) =>
        activity.AdditionalProperties.Keys.FirstOrDefault(key => StringComparer.OrdinalIgnoreCase.Equals(key, PossibleOutcomesName));

    /// <summary>The literal items of an Elsa 3 PossibleOutcomes value; null when an expression decides them.</summary>
    internal static IReadOnlyList<string>? PossibleOutcomeItems(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Undefined || !Elsa3TypedValues.IsBound(value))
            return [];

        string? text = null;
        if (Elsa3TypedValues.TryGetLiteral(value, out var literal))
            text = literal;
        else if (Elsa3TypedValues.TryGetExpression(value, out var type, out var expression) &&
                 string.Equals(type, "Object", StringComparison.OrdinalIgnoreCase))
            text = expression.ValueKind == JsonValueKind.String ? expression.GetString() : expression.GetRawText();
        if (text is null)
            return null;

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind != JsonValueKind.Array
                ? null
                : document.RootElement.EnumerateArray()
                    .Select(item => item.ValueKind switch
                    {
                        JsonValueKind.String => item.GetString(),
                        JsonValueKind.Number => item.GetRawText(),
                        _ => null
                    })
                    .OfType<string>()
                    .ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A converted setter selects outcomes the node must declare: its literal names and, for computed names, the
    /// converter-declared catch-all with no connection (spec 1208 FR-027, Q7). They join the node's possible outcomes,
    /// so publication pins them and the graph conversion can connect them.
    /// </summary>
    private static void DeclareScriptOutcomes(
        DiagnosticScope input,
        ActivityProperty property,
        string? possibleOutcomesKey,
        Elsa3ScriptOutcomeConversion conversion,
        List<Elsa3MigrationDiagnostic> diagnostics)
    {
        var key = possibleOutcomesKey ?? "possibleOutcomes";
        var existing = possibleOutcomesKey is null ? [] : PossibleOutcomeItems(property.Activity.AdditionalProperties[possibleOutcomesKey]) ?? [];
        var declared = existing
            .Concat(conversion.LiteralOutcomes)
            .Concat(conversion.CatchAll is null ? [] : [conversion.CatchAll])
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (declared.Length == existing.Count)
            return;

        var original = possibleOutcomesKey is null
            ? JsonSerializer.SerializeToElement(new { typeName = "System.Collections.Generic.ICollection`1[[System.String]]" }, JsonBaseline.Options)
            : property.Activity.AdditionalProperties[possibleOutcomesKey];
        property.Activity.AdditionalProperties[key] = Elsa3Literal(original, JsonSerializer.Serialize(declared, JsonBaseline.Options));

        if (conversion.CatchAll is { } catchAll)
        {
            diagnostics.Add(CreateDiagnostic(
                input,
                property.ActivityNodeId,
                property.ActivityPath,
                property.StablePropertyKey,
                Elsa3ImportDiagnosticCodes.ScriptOutcomeCatchAll,
                $"The script sets an outcome computed at run time. A name outside its possible outcomes now selects the declared outcome '{catchAll}', which has no connection, so that path ends as it did in Elsa 3.",
                "Connect the catch-all outcome to handle unexpected names, or list every outcome the script can set.",
                $"{property.JsonPath}.expression.value",
                memoryReferenceId: null,
                Elsa3MigrationDiagnosticSeverity.Info));
        }
    }

    private static JsonElement Elsa3Literal(JsonElement original, string value)
        => Elsa3TypedValues.WithLiteral(original, value);

    private static string ArgumentAccess(string name) =>
        name.Length > 0 && (char.IsLetter(name[0]) || name[0] is '_' or '$') &&
        name.Skip(1).All(character => char.IsLetterOrDigit(character) || character is '_' or '$')
            ? $"args.{name}"
            : $"args[{JsonSerializer.Serialize(name, JsonBaseline.Options)}]";

    private static Elsa3ExpressionParameterResolution ResolveAmbient(
        Elsa3WorkflowDefinition definition,
        ActivityProperty consumer,
        IReadOnlyList<Elsa3MemoryOccurrence> outputs,
        IReadOnlyDictionary<string, int> nodeOrder,
        AccessorScope accessors,
        Elsa3AmbientReference ambient)
    {
        // Elsa 3 put these into the branch's own scope, shadowing a parent variable or input of the same name, so a read
        // that would resolve against the parent is refused too: it would silently read the parent's value.
        return !accessors.InBulkDispatchBranch(consumer.Activity) || !IsBulkDispatchChildResult(ambient)
            ? ResolveAmbientCore(definition, consumer, outputs, nodeOrder, accessors, ambient)
            : Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ActivityDiagnosticCodes.BulkDispatchChildResultRead,
                $"A bulk dispatch branch reads '{ambient.Name}', which Elsa 3 passed the branch about the child that ended. An Elsa 4 branch does not get the child's result.",
                "Remove the read from the branch before converting; the child's result is not available in the branch yet. To act on each child's result, do so in the child workflow."));
    }

    /// <summary>
    /// What Elsa 3 passed a bulk dispatch branch about the child (spec 1242 FR-019): the <c>ChildInstanceId</c> variable and
    /// the inputs <c>WorkflowOutput</c>, <c>WorkflowInstanceId</c>, <c>WorkflowStatus</c> and <c>WorkflowSubStatus</c>.
    /// </summary>
    private static bool IsBulkDispatchChildResult(Elsa3AmbientReference ambient) =>
        ambient.Kind switch
        {
            Elsa3AmbientReferenceKind.Variable => ambient.Name.Equals("ChildInstanceId", StringComparison.OrdinalIgnoreCase),
            Elsa3AmbientReferenceKind.WorkflowRequest => BulkDispatchChildInputs.Contains(ambient.Name),
            Elsa3AmbientReferenceKind.GeneratedAccessor => ambient.Name.Equals("ChildInstanceId", StringComparison.Ordinal) ||
                                                           BulkDispatchChildInputs.Contains(ambient.Name),
            _ => false
        };

    private static readonly HashSet<string> BulkDispatchChildInputs =
        new(["WorkflowOutput", "WorkflowInstanceId", "WorkflowStatus", "WorkflowSubStatus"], StringComparer.OrdinalIgnoreCase);

    private static Elsa3ExpressionParameterResolution ResolveAmbientCore(
        Elsa3WorkflowDefinition definition,
        ActivityProperty consumer,
        IReadOnlyList<Elsa3MemoryOccurrence> outputs,
        IReadOnlyDictionary<string, int> nodeOrder,
        AccessorScope accessors,
        Elsa3AmbientReference ambient)
    {
        // A graph body is a closed scope: its request inputs are the reusable's own inputs and its root
        // variables are the reusable's variables, so the same lowering as a workflow's reads the reusable's values.
        switch (ambient.Kind)
        {
            case Elsa3AmbientReferenceKind.WorkflowRequest:
            {
                var matches = definition.Inputs
                    .Where(value => value.Name.Equals(ambient.Name, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                return matches.Length switch
                {
                    1 => Elsa3ExpressionParameterResolution.Success(
                        new WorkflowRequestExpressionParameterBinding(matches[0].Name),
                        Elsa3ScriptValueKinds.Classify(matches[0].Type)),
                    0 => MissingAmbient(ambient),
                    _ => AmbiguousAmbient(ambient),
                };
            }
            case Elsa3AmbientReferenceKind.Variable:
                return ResolveVariableByName(definition, consumer, outputs, nodeOrder, accessors, ambient);
            case Elsa3AmbientReferenceKind.ActivityResult:
            {
                // Spec 1245 FR-010: Elsa 3's Execute Workflow result has no Elsa 4 output to read it from.
                if (accessors.WrappedNodeNames.Contains(ambient.Name))
                    return Elsa3ExpressionParameterResolution.Failure(Elsa3WrappedResultReads.LiquidOutputRoot(ambient.Name));
                var stableKey = ToStableKey(ambient.Name);
                var matches = outputs
                    .Where(output => output.StablePropertyKey.Equals(stableKey, StringComparison.Ordinal) &&
                                     !output.ActivityNodeId.Equals(consumer.ActivityNodeId, StringComparison.Ordinal))
                    .ToArray();
                if (matches.Length == 0)
                    return MissingAmbient(ambient);
                if (matches.Length > 1)
                    return AmbiguousAmbient(ambient);

                var producer = matches[0];
                if (IsCarriedValue(producer, consumer))
                {
                    return Elsa3ExpressionParameterResolution.Success(
                        new VariableExpressionParameterBinding(producer.ActivityNodeId, producer.StablePropertyKey));
                }
                if (accessors.WrappedResults.Values.Contains(producer.ActivityNodeId, StringComparer.Ordinal) &&
                    producer.StablePropertyKey.Equals("Output", StringComparison.Ordinal))
                    return Elsa3ExpressionParameterResolution.Failure(Elsa3WrappedResultReads.LiquidOutputRoot(producer.ActivityNodeId));
                if (ProducerReadIssue(producer, consumer, nodeOrder, $"Activity result '{ambient.Name}'", guidance => guidance) is { } readIssue)
                    return Elsa3ExpressionParameterResolution.Failure(readIssue);
                return Elsa3ExpressionParameterResolution.Success(
                    new ActivityResultExpressionParameterBinding(producer.ActivityNodeId, producer.StablePropertyKey));
            }
            case Elsa3AmbientReferenceKind.GeneratedAccessor:
                return ResolveGeneratedAccessor(definition, consumer, outputs, nodeOrder, accessors, ambient.Name);
            case Elsa3AmbientReferenceKind.GeneratedSetter:
                return ResolveGeneratedSetter(definition, consumer, outputs, nodeOrder, accessors, ambient.Name);
            case Elsa3AmbientReferenceKind.EvaluatorArgument:
                // Spec 1242 FR-015: Elsa 3 evaluated a bulk dispatch's correlation function with the item as its argument.
                if (accessors.BulkDispatchItem(consumer) is { } bulk &&
                    ambient.Name.Equals(CamelCase(bulk.ItemKey), StringComparison.Ordinal))
                    return BulkDispatchItemRead(consumer, accessors, bulk.BulkNodeId);
                return Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                    "JavaScript reads 'args', the arguments Elsa 3 handed to an expression when it evaluated it. An Elsa 4 expression has no 'args'.",
                    "In Elsa 3, read the value from a variable or a workflow input instead, for example 'getVariable(\"AcmeOrder\")' or 'getInput(\"AcmeOrderId\")', and run the migration again."));
            default:
                throw new ArgumentOutOfRangeException(nameof(ambient), ambient.Kind, "Unknown ambient reference kind.");
        }
    }

    /// <summary>
    /// Why <paramref name="consumer"/> cannot read <paramref name="producer"/>'s activity result: the producer sits in another
    /// structural frame, or does not come before the consumer in node order. Null when it can.
    /// </summary>
    private static Elsa3ExpressionRewriteIssue? ProducerReadIssue(
        Elsa3MemoryOccurrence producer,
        ActivityProperty consumer,
        IReadOnlyDictionary<string, int> nodeOrder,
        string subject,
        Func<string, string> guidance)
    {
        if (!producer.StructuralFrameId.Equals(consumer.StructuralFrameId, StringComparison.Ordinal))
            return new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.CrossFrameReference,
                $"{subject} cannot be read here: the activity that gives the value sits in another container than the activity that reads it. In Elsa 4 an activity reads another activity's output directly only when both sit in the same container.",
                guidance("In Elsa 3, store the producing activity's output in a variable that the workflow itself declares, read that variable here, and run the migration again."));
        if (nodeOrder[producer.ActivityNodeId] >= nodeOrder[consumer.ActivityNodeId])
            return new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.UnresolvableReferenceShape,
                $"{subject} cannot be read here: the export does not list the activity that gives the value before the activity that reads it, so the converter cannot hand the value over directly.",
                guidance("In Elsa 3, store the producing activity's output in a variable that the workflow itself declares, read that variable here, and run the migration again."));
        return null;
    }

    /// <summary>
    /// Spec 1245 FR-010: the Elsa 3 ExecuteWorkflow result captures whose reads can be rewritten (variable id to capturing
    /// node id), and the refusals of the others, by memory id: a capture into a memory slot that is no workflow variable,
    /// or a variable that something else also writes (another capture, a Set Variable node, a declared initial value, or a
    /// script write by literal or computed name), since its reads would then see two shapes.
    /// </summary>
    private static Dictionary<string, List<(string Message, string Guidance)>> WrappedResultRefusals(
        Elsa3ConversionPlan? plan,
        IReadOnlyList<ActivityProperty> properties,
        IReadOnlyList<Elsa3MemoryOccurrence> outputs,
        IReadOnlyDictionary<string, Elsa3Variable[]> variablesById,
        IReadOnlySet<string> containerVariableIds,
        Func<Elsa3Activity, string, bool>? isScriptBody,
        out Dictionary<string, string> wrapped)
    {
        wrapped = new Dictionary<string, string>(StringComparer.Ordinal);
        var refusals = new Dictionary<string, List<(string Message, string Guidance)>>(StringComparer.Ordinal);
        if (plan is null || plan.WrappedResults.Count == 0)
            return refusals;

        var scriptWrites = properties
            .Where(property => property.Expression is { } expression && !string.IsNullOrWhiteSpace(expression.Value) &&
                               (expression.Type.Equals("JavaScript", StringComparison.OrdinalIgnoreCase) ||
                                isScriptBody?.Invoke(property.Activity, property.PropertyName) == true))
            .Select(property => (property.ActivityNodeId, Writes: Elsa3ExpressionRewriter.FindVariableWrites(property.Expression!.Value)))
            .Where(item => item.Writes.Count > 0)
            .ToArray();

        foreach (var (memoryId, capturing) in plan.WrappedResults.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            if (variablesById.GetValueOrDefault(memoryId) is not [var variable])
            {
                // A container-scope capture is refused by the capture lowering itself; several declarations are ambiguous
                // wherever they are read.
                if (!containerVariableIds.Contains(memoryId) && !variablesById.ContainsKey(memoryId))
                    refusals[memoryId] = [Elsa3WrappedResultReads.NotAVariable(memoryId)];
                continue;
            }

            var writers = new List<string>();
            writers.AddRange(outputs
                .Where(output => output.MemoryReferenceId.Equals(memoryId, StringComparison.Ordinal) &&
                                 !output.ActivityNodeId.Equals(capturing, StringComparison.Ordinal))
                .Select(output => $"activity '{output.ActivityNodeId}' (its output '{output.StablePropertyKey}')"));
            writers.AddRange(plan.Nodes.Values
                .Where(node => node.Intrinsic?.Variable is { IsWorkflowScope: true } reference &&
                               StringComparer.Ordinal.Equals(reference.ReferenceKey, memoryId))
                .Select(node => $"Set Variable activity '{Elsa3ConversionDiagnostics.NodeId(node.Node)}'"));
            if (!string.IsNullOrEmpty(variable.Value))
                writers.Add("its declared initial value");
            foreach (var (nodeId, writes) in scriptWrites)
            {
                if (writes.FirstOrDefault(write => Writes(write, variable)) is { } write)
                    writers.Add(write.Kind == Elsa3ScriptWriteKind.Computed
                        ? $"a script in activity '{nodeId}' that writes variables by a computed name"
                        : $"a script in activity '{nodeId}'");
            }

            var list = writers.Distinct(StringComparer.Ordinal).Select(writer => Elsa3WrappedResultReads.OtherWriter(variable.Name, writer)).ToList();
            if (list.Count > 0)
                refusals[memoryId] = list;
            else
                wrapped[memoryId] = capturing;
        }

        return refusals;

        static bool Writes(Elsa3ScriptVariableWrite write, Elsa3Variable variable) => write.Kind switch
        {
            Elsa3ScriptWriteKind.Computed => true,
            Elsa3ScriptWriteKind.VariableName => write.Name!.Equals(variable.Name, StringComparison.OrdinalIgnoreCase) ||
                                                 write.Name.Equals(variable.Id, StringComparison.Ordinal),
            _ => HasGeneratedAccessor(variable.Name, write.Name!)
        };
    }

    /// <summary>
    /// A computed name (<c>getVariable(expr)</c>, <c>variables[expr]</c>, a computed <c>setVariable</c>, or the
    /// <c>variables</c> root used as a value) inside an Elsa 3 loop body, or where a loop left its last pass's variable
    /// behind, could name that per-pass variable, which the Elsa 4 run-time lookup does not know (#5873, spec 1243 FR-013):
    /// refused with guidance to use a literal name, which converts to the loop's own variable.
    /// </summary>
    private static bool RefusedComputedPassRead(
        DiagnosticScope input,
        ActivityProperty property,
        AccessorScope accessors,
        List<Elsa3MigrationDiagnostic> diagnostics)
    {
        var reachable = accessors.PassReachable(property.Activity);
        if (reachable.Count == 0)
            return false;

        var names = string.Join(", ", reachable.Select(pass => pass.ScopeNodeId is { } loop ? $"'{pass.Name}' of loop '{loop}'" : $"'{pass.Name}'"));
        diagnostics.Add(CreateDiagnostic(
            input,
            property,
            Elsa3ActivityDiagnosticCodes.ValueOutsideContract,
            $"JavaScript reads or writes a variable by a name it computes when it runs (for example getVariable('Acme' + kind)). In Elsa 3 such a name could also reach the per-pass variables {names}: variables a loop sets again on every pass, inside the loop body or left behind by a loop. Elsa 4 cannot find a loop's value by a computed name.",
            $"In Elsa 3, replace the computed name in this script by fixed names, such as getVariable('{reachable[0].Name}') for the loop's value, and run the migration again. " +
            "Before: 'getVariable(\"Acme\" + kind)'. After: 'kind === \"Total\" ? getVariable(\"AcmeTotal\") : getVariable(\"AcmeCount\")'.",
            $"{property.JsonPath}.expression.value"));
        return true;
    }

    /// <summary>
    /// A read of a variable by its literal name (#5873): an enclosing Elsa 3 loop's per-pass variable where Elsa 3 read it on
    /// every run, a refusal where that depended on what ran before, otherwise the nearest enclosing container's variable
    /// (#6321), and then the workflow's.
    /// </summary>
    private static Elsa3ExpressionParameterResolution ResolveVariableByName(
        Elsa3WorkflowDefinition definition,
        ActivityProperty consumer,
        IReadOnlyList<Elsa3MemoryOccurrence> outputs,
        IReadOnlyDictionary<string, int> nodeOrder,
        AccessorScope accessors,
        Elsa3AmbientReference ambient)
    {
        var pass = accessors.PassRead(consumer.Activity, ambient.Name);
        return pass.Kind switch
        {
            Elsa3PassReadKind.Loop => ResolvePassVariable(consumer, accessors, pass),
            Elsa3PassReadKind.Ambiguous => Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.AmbiguousReference,
                $"JavaScript reads '{pass.Name}', an Elsa 3 loop's per-pass variable (a variable the loop sets again on every pass), but {pass.Reason}, so the value Elsa 3 read depended on what ran before.",
                $"In Elsa 3, add a variable with a name of its own, copy the loop's value into it with a Set Variable at the start of the loop body, and read that variable instead of '{pass.Name}'. Then run the migration again.")),
            _ => accessors.ContainerVariables(consumer.Activity, ambient.Name) is { Count: > 0 } declared
                ? ResolveContainerVariable(consumer, accessors, ambient, declared)
                : ResolveDeclaredVariable(definition, consumer, outputs, nodeOrder, accessors, ambient),
        };
    }

    /// <summary>The variables of exactly this name on the nearest enclosing container that declares one (#6321).</summary>
    private static IReadOnlyList<(string ScopeNodeId, Elsa3Variable Variable)> ContainerVariables(Elsa3ConversionPlan plan, Elsa3Activity node, string name)
    {
        for (var parent = plan.Find(node)?.Parent; parent is not null && plan.Find(parent) is { } container; parent = container.Parent)
        {
            var declared = container.Variables
                .Where(variable => variable.Source.Name.Equals(name, StringComparison.Ordinal))
                .Select(variable => (Elsa3ConversionDiagnostics.NodeId(parent), variable.Source))
                .ToArray();
            if (declared.Length > 0)
                return declared;
        }

        return [];
    }

    /// <summary>
    /// A read of an enclosing container's variable (#6321), pinned to that container. A loop between the two may give
    /// Elsa 4 a value of the same name, which Elsa 3 did not have: refused rather than read that value.
    /// </summary>
    private static Elsa3ExpressionParameterResolution ResolveContainerVariable(
        ActivityProperty consumer,
        AccessorScope accessors,
        Elsa3AmbientReference ambient,
        IReadOnlyList<(string ScopeNodeId, Elsa3Variable Variable)> declared)
    {
        if (declared is not [var (scopeNodeId, variable)])
            return AmbiguousAmbient(ambient);

        var nearest = accessors.AncestorScopeNames(consumer.Activity).First(scope => StringComparer.Ordinal.Equals(scope.Name, variable.Name));
        if (!StringComparer.Ordinal.Equals(nearest.ScopeNodeId, scopeNodeId))
            return Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.ResolutionDiffers,
                $"JavaScript reads variable '{variable.Name}' of '{scopeNodeId}', but loop '{nearest.ScopeNodeId}' between the two has a value named '{variable.Name}', which Elsa 4 would read instead (nearest scope first).",
                $"In Elsa 3, rename the variable '{variable.Name}' that '{scopeNodeId}' declares, use the new name in the expressions that read it, and run the migration again."));

        return Elsa3ExpressionParameterResolution.SuccessVariable(
            new VariableExpressionParameterBinding(scopeNodeId, variable.Id), variable.Name, Elsa3ScriptValueKinds.Classify(variable.TypeName, variable.IsArray));
    }

    /// <summary>
    /// Spec 1245 FR-010: an ExecuteWorkflow result variable bound directly into another activity's input becomes a
    /// JavaScript expression that rebuilds Elsa 3's value from the variable and the capturing node's outputs.
    /// </summary>
    private void LowerWrappedBinding(
        Elsa3WorkflowDefinition definition,
        DiagnosticScope input,
        ActivityProperty property,
        Elsa3Variable variable,
        IReadOnlyList<Elsa3MemoryOccurrence> outputs,
        IReadOnlyDictionary<string, int> nodeOrder,
        AccessorScope accessors,
        string path,
        List<Elsa3MigrationDiagnostic> diagnostics)
    {
        var rewrite = expressionRewriter.Rewrite(
            "JavaScript",
            $"getVariable({JsonSerializer.Serialize(variable.Name, JsonBaseline.Options)})",
            ExpressionResultType(property, accessors),
            ambient => ResolveAmbient(definition, property, outputs, nodeOrder, accessors, ambient));
        if (!rewrite.Succeeded)
        {
            foreach (var issue in rewrite.Issues)
                diagnostics.Add(CreateDiagnostic(input, property, issue.Code, issue.Message, issue.Guidance, path, variable.Id));
            return;
        }

        property.Activity.AdditionalProperties[property.PropertyName] = CreateArgument(
            property.Value,
            rewrite.Definition!.Language,
            JsonSerializer.SerializeToElement(rewrite.Definition, JsonBaseline.Options));
    }

    /// <summary>
    /// A read of an Elsa 3 loop's per-pass variable (#5873): the loop's Elsa 4 variable, pinned to the loop node. Elsa 4
    /// resolves that variable's name nearest scope first, so where a scope between the read and the loop declares the same
    /// Elsa 4 name, the read is refused rather than reach that scope's value.
    /// </summary>
    private static Elsa3ExpressionParameterResolution ResolvePassVariable(
        ActivityProperty consumer,
        AccessorScope accessors,
        Elsa3PassRead pass)
    {
        var name = pass.Name;
        var loopVariable = pass.LoopVariable!;
        var nearest = accessors.AncestorScopeNames(consumer.Activity)
            .FirstOrDefault(scope => StringComparer.Ordinal.Equals(scope.Name, loopVariable));
        if (nearest.Name is not null && !StringComparer.Ordinal.Equals(nearest.ScopeNodeId, pass.ScopeNodeId))
            return Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.ResolutionDiffers,
                $"JavaScript reads '{name}', loop '{pass.ScopeNodeId}''s per-pass value, which converts to its '{loopVariable}', but '{nearest.ScopeNodeId}' between the read and the loop also declares '{loopVariable}', which Elsa 4 would read instead (nearest scope first).",
                $"Rename the variable '{loopVariable}' that '{nearest.ScopeNodeId}' declares in the Elsa 3 workflow before import."));

        // Elsa 3 handed the script a number for an index, and the item as the collection held it.
        return Elsa3ExpressionParameterResolution.SuccessVariable(
            new VariableExpressionParameterBinding(pass.ScopeNodeId!, loopVariable), loopVariable, Elsa3ScriptValueKinds.Classify(loopVariable == "currentItem" ? null : "Int32"));
    }

    /// <summary>Whether an Elsa 3 type name is <c>HttpResponseMessage</c>, bare, namespaced or assembly-qualified.</summary>
    private static bool IsHttpResponseType(string? typeName) =>
        typeName?.Split(',')[0].Trim() is "HttpResponseMessage" or "System.Net.Http.HttpResponseMessage";

    /// <summary>How a refusal names the slot of a dropped capture: its workflow variable, or the bare memory slot.</summary>
    private static string DroppedSubject(string memoryId, IReadOnlyDictionary<string, Elsa3Variable[]> variablesById) =>
        variablesById.GetValueOrDefault(memoryId) is [var variable] ? $"variable '{variable.Name}'" : $"memory slot '{memoryId}'";

    /// <summary>A read of a variable the workflow declares, by name or id.</summary>
    private static Elsa3ExpressionParameterResolution ResolveDeclaredVariable(
        Elsa3WorkflowDefinition definition,
        ActivityProperty consumer,
        IReadOnlyList<Elsa3MemoryOccurrence> outputs,
        IReadOnlyDictionary<string, int> nodeOrder,
        AccessorScope accessors,
        Elsa3AmbientReference ambient)
    {
        var matches = definition.Variables
            .Where(value => value.Name.Equals(ambient.Name, StringComparison.OrdinalIgnoreCase) ||
                            value.Id.Equals(ambient.Name, StringComparison.Ordinal))
            .ToArray();
        // #6418: before the loop branch, which would bind a read in the loop's body to the loop's current value.
        if (matches.Length == 1 && accessors.DroppedCaptures.TryGetValue(matches[0].Id, out var droppedBy))
            return Elsa3ExpressionParameterResolution.Failure(Elsa3DroppedCaptureReads.Use($"variable '{matches[0].Name}'", droppedBy, accessors.DroppedOtherWriters.GetValueOrDefault(droppedBy)));

        if (matches.Length == 1 &&
            outputs.FirstOrDefault(output => IsLoopVariable(output) &&
                                             output.MemoryReferenceId.Equals(matches[0].Id, StringComparison.Ordinal)) is { } loop)
        {
            if (!IsCarriedValue(loop, consumer))
                return Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
                    Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
                    $"Variable '{ambient.Name}' holds loop '{loop.ActivityNodeId}''s current value, which Elsa 4 keeps only inside the loop body. This expression reads it outside that loop.",
                    "In Elsa 3, read the value inside the loop's body. When a step outside the loop needs it, add a second variable, copy the loop's value into it with a Set Variable inside the loop's body, and read that second variable here. Then run the migration again."));

            var binding = new VariableExpressionParameterBinding(loop.ActivityNodeId, loop.StablePropertyKey);
            // The Elsa 3 variable the loop wrote declares what the current value was in a script (FR-016, FR-032).
            var loopKind = Elsa3ScriptValueKinds.Classify(matches[0].TypeName, matches[0].IsArray);
            if (!Elsa3LoopVariableReferencesRewrite.LoopVariableKeys.Contains(loop.StablePropertyKey))
                return Elsa3ExpressionParameterResolution.Success(binding, loopKind);

            // An Elsa 4 script reads a loop's current value as the loop's iteration value, by name, nearest scope
            // first (spec 1222 FR-004a). Inside a nested loop of the same kind the name reaches the inner loop's
            // value, not this one: refuse rather than read another value (FR-031).
            var nearest = accessors.AncestorScopeNames(consumer.Activity)
                .FirstOrDefault(scope => StringComparer.Ordinal.Equals(scope.Name, loop.StablePropertyKey));
            if (nearest.Name is not null && !StringComparer.Ordinal.Equals(nearest.ScopeNodeId, loop.ActivityNodeId))
                return Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
                    Elsa3ImportDiagnosticCodes.ResolutionDiffers,
                    $"Variable '{ambient.Name}' holds loop '{loop.ActivityNodeId}''s current value, but the script runs inside the nested loop '{nearest.ScopeNodeId}', whose own '{loop.StablePropertyKey}' Elsa 4 would read instead.",
                    "Copy the outer loop's current value into another variable inside the outer loop's body, and read that variable, before import."));

            return Elsa3ExpressionParameterResolution.SuccessVariable(binding, loop.StablePropertyKey, loopKind);
        }

        // Spec 1222 FR-031: Elsa 4 resolves the name nearest scope first, so an enclosing container's variable of
        // the same name would be read instead of the workflow variable this conversion binds. Refuse rather than
        // change what the script reads.
        if (matches.Length == 1 &&
            accessors.AncestorScopeNames(consumer.Activity).Any(scope => StringComparer.Ordinal.Equals(scope.Name, matches[0].Name)))
        {
            return Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.ResolutionDiffers,
                $"JavaScript reads workflow variable '{matches[0].Name}', but an enclosing container or loop also declares '{matches[0].Name}', which Elsa 4 would read instead (nearest scope first).",
                "Rename one of the two variables in the Elsa 3 workflow before import."));
        }

        if (matches.Length == 1 && accessors.WrappedResults.TryGetValue(matches[0].Id, out var capturing))
        {
            var producer = outputs.First(output => output.ActivityNodeId.Equals(capturing, StringComparison.Ordinal) &&
                                                   output.MemoryReferenceId.Equals(matches[0].Id, StringComparison.Ordinal));
            return Elsa3ExpressionParameterResolution.SuccessVariable(
                    new VariableExpressionParameterBinding(VariableReference.WorkflowScopeId, matches[0].Id), matches[0].Name,
                    Elsa3ScriptValueKinds.Classify(matches[0].TypeName, matches[0].IsArray))
                .WithWrappedResult(new Elsa3WrappedResultRead(capturing, ProducerReadIssue(producer, consumer, nodeOrder,
                    $"Execute Workflow '{capturing}''s outputs, read through variable '{matches[0].Name}',",
                    Elsa3WrappedResultReads.ProducerReadGuidance) is { } readIssue
                    // The read is refused only where it needs more than .Output: the whole result, or a member the node's
                    // own outputs rebuild. The text says that, not that the order is wrong, which the author cannot see.
                    ? readIssue.Code == Elsa3ImportDiagnosticCodes.UnresolvableReferenceShape
                        ? Elsa3WrappedResultReads.WholeResultHeld(matches[0].Name, capturing)
                        : readIssue
                    : null));
        }

        return matches.Length switch
        {
            1 => Elsa3ExpressionParameterResolution.SuccessVariable(
                new VariableExpressionParameterBinding(VariableReference.WorkflowScopeId, matches[0].Id), matches[0].Name,
                Elsa3ScriptValueKinds.Classify(matches[0].TypeName, matches[0].IsArray)),
            0 when accessors.IsReusable && !definition.Inputs.Any(value => value.Name.Equals(ambient.Name, StringComparison.OrdinalIgnoreCase)) =>
                MissingInReusable(ambient),
            0 => MissingAmbient(ambient),
            _ => AmbiguousAmbient(ambient),
        };
    }

    /// <summary>
    /// Resolves <c>get{name}()</c> to the declaration Elsa 3 generated it for, in Elsa 3's registration order: an
    /// activity output accessor shadows everything (and is not lowered), then a workflow input (verbatim name; in a
    /// reusable run Elsa 3 declares inputs as variables instead), then a variable (Pascal-cased name). Spec 247 R-2.
    /// </summary>
    private static Elsa3ExpressionParameterResolution ResolveGeneratedAccessor(
        Elsa3WorkflowDefinition definition,
        ActivityProperty consumer,
        IReadOnlyList<Elsa3MemoryOccurrence> outputs,
        IReadOnlyDictionary<string, int> nodeOrder,
        AccessorScope accessors,
        string name)
    {
        Elsa3ExpressionParameterResolution Resolve(Elsa3AmbientReferenceKind kind, string declared) =>
            ResolveAmbient(definition, consumer, outputs, nodeOrder, accessors, new Elsa3AmbientReference(kind, declared));

        if (accessors.ActivityNames.Any(activity =>
                name.Length > activity.Length + "From".Length && name.EndsWith($"From{activity}", StringComparison.Ordinal)))
        {
            return Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.ForbiddenCapability,
                $"JavaScript uses 'get{name}'. Elsa 3 generated that function to read an activity's output by the activity's name (get<Output>From<Activity>). The converter does not convert that way of reading an output.",
                "In Elsa 3, store the activity's output in a variable (select a variable for that output on the activity) and read the variable in the script, for example 'getAcmeResult()' for a variable 'AcmeResult'. Then run the migration again."));
        }

        if (!accessors.IsReusable)
        {
            var inputs = definition.Inputs.Where(value => value.Name.Equals(name, StringComparison.Ordinal)).ToArray();
            if (inputs.Length > 1)
                return AmbiguousAmbient(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedAccessor, name));
            if (inputs.Length == 1)
                return Resolve(Elsa3AmbientReferenceKind.WorkflowRequest, inputs[0].Name);
        }

        // #5873, #6321: the accessor Elsa 3 registered last reads its name from the reader outwards (an input's accessor: above).
        if (ScopedAccessorName(consumer, accessors, name) is { } scopedName)
            return ResolveVariableByName(definition, consumer, outputs, nodeOrder, accessors, new Elsa3AmbientReference(Elsa3AmbientReferenceKind.Variable, scopedName));

        var variables = definition.Variables.Where(value => HasAccessor(value.Name, name)).ToArray();
        var inputVariables = accessors.IsReusable
            ? definition.Inputs.Where(value => HasAccessor(value.Name, name)).ToArray()
            : [];
        if (variables.Length + inputVariables.Length > 1)
            return AmbiguousAmbient(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedAccessor, name));
        if (variables.Length == 1)
            return ResolveDeclaredVariable(definition, consumer, outputs, nodeOrder, accessors,
                new Elsa3AmbientReference(Elsa3AmbientReferenceKind.Variable, variables[0].Id));
        if (inputVariables.Length == 1)
            return Resolve(Elsa3AmbientReferenceKind.WorkflowRequest, inputVariables[0].Name);

        // Spec 1242 FR-015: a bulk dispatch's correlation function reads its item through the accessor Elsa 3 generated for
        // the item key. A workflow input or variable of that name won above, as Elsa 3's EvaluatingJavaScript handler
        // overwrote the item's accessor with it.
        if (accessors.BulkDispatchItem(consumer) is { } bulk && name.Equals(bulk.ItemKey, StringComparison.Ordinal))
            return BulkDispatchItemRead(consumer, accessors, bulk.BulkNodeId);

        if (accessors.IsReusable)
            return Elsa3ExpressionParameterResolution.NotFound(Elsa3ExpressionRewriteIssue.HostFunctionMissing(
                $"get{name}",
                $"JavaScript calls 'get{name}', but this reusable workflow declares no variable or input '{name}'. {CallersVariable}",
                $"{ReadCallersVariableGuidance(name)} If the script means a function the Elsa 3 host registered: {Elsa3ExpressionRewriter.UndeclaredFunctionGuidance($"get{name}")}"));

        return Elsa3ExpressionParameterResolution.NotFound(Elsa3ExpressionRewriteIssue.HostFunctionMissing(
            $"get{name}",
            $"JavaScript calls 'get{name}', which an Elsa 4 script cannot call: it is not a function of the script itself, not an Elsa 4 built-in function and not a function registered on the Elsa 4 host.",
            $"If the script means to read a variable or workflow input named '{name}', add that variable or input to the Elsa 3 workflow, or correct the name in the script, and run the migration again. {Elsa3ExpressionRewriter.UndeclaredFunctionGuidance($"get{name}")}"));

        static bool HasAccessor(string declared, string accessor) => HasGeneratedAccessor(declared, accessor);
    }

    /// <summary>
    /// A bulk dispatch's item, read by its Dispatch node as the bulk node's <c>currentItem</c> (spec 1242 FR-015). Elsa 4
    /// resolves the name nearest scope first, so a scope between them that declares <c>currentItem</c> is refused.
    /// </summary>
    private static Elsa3ExpressionParameterResolution BulkDispatchItemRead(ActivityProperty consumer, AccessorScope accessors, string bulkNodeId)
    {
        const string currentItem = "currentItem";
        var nearest = accessors.AncestorScopeNames(consumer.Activity)
            .FirstOrDefault(scope => StringComparer.Ordinal.Equals(scope.Name, currentItem));
        if (nearest.Name is not null && !StringComparer.Ordinal.Equals(nearest.ScopeNodeId, bulkNodeId))
            return Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
                Elsa3ImportDiagnosticCodes.ResolutionDiffers,
                $"The correlation function reads the item of bulk dispatch '{bulkNodeId}', which converts to its '{currentItem}', but '{nearest.ScopeNodeId}' also declares '{currentItem}', which Elsa 4 would read instead.",
                $"Rename the variable '{currentItem}' that '{nearest.ScopeNodeId}' declares in the Elsa 3 workflow before import."));

        return Elsa3ExpressionParameterResolution.SuccessVariable(
            new VariableExpressionParameterBinding(bulkNodeId, currentItem), currentItem, Elsa3ScriptValueKinds.Classify(null));
    }

    private static string CamelCase(string name) =>
        name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>
    /// Resolves <c>set{name}(value)</c> to the variable Elsa 3 generated it for. Elsa 3 generated setters for variables only
    /// (Pascal-cased name): workflow inputs are read-only and activity outputs have getters only. In a reusable run Elsa 3
    /// declared each input as a variable of the reusable's own scope, so a setter exists for it there. Spec 247 R-2.
    /// </summary>
    private static Elsa3ExpressionParameterResolution ResolveGeneratedSetter(
        Elsa3WorkflowDefinition definition,
        ActivityProperty consumer,
        IReadOnlyList<Elsa3MemoryOccurrence> outputs,
        IReadOnlyDictionary<string, int> nodeOrder,
        AccessorScope accessors,
        string name)
    {
        // #5873, #6321: the setter Elsa 3 registered last writes its name from the writer outwards.
        if (ScopedAccessorName(consumer, accessors, name) is { } scopedName)
            return ResolveVariableByName(definition, consumer, outputs, nodeOrder, accessors, new Elsa3AmbientReference(Elsa3AmbientReferenceKind.Variable, scopedName));

        var variables = definition.Variables.Where(value => HasGeneratedAccessor(value.Name, name)).ToArray();
        var inputVariables = accessors.IsReusable
            ? definition.Inputs.Where(value => HasGeneratedAccessor(value.Name, name)).ToArray()
            : [];
        if (variables.Length + inputVariables.Length > 1)
            return AmbiguousAmbient(new Elsa3AmbientReference(Elsa3AmbientReferenceKind.GeneratedSetter, name));
        if (variables.Length == 1)
            return ResolveDeclaredVariable(definition, consumer, outputs, nodeOrder, accessors,
                new Elsa3AmbientReference(Elsa3AmbientReferenceKind.Variable, variables[0].Id));
        if (inputVariables.Length == 1)
            return ResolveAmbient(definition, consumer, outputs, nodeOrder, accessors,
                new Elsa3AmbientReference(Elsa3AmbientReferenceKind.WorkflowRequest, inputVariables[0].Name));

        if (accessors.IsReusable)
            return Elsa3ExpressionParameterResolution.NotFound(Elsa3ExpressionRewriteIssue.HostFunctionMissing(
                $"set{name}",
                $"JavaScript calls 'set{name}', but this reusable workflow declares no variable '{name}'. {CallersVariable}",
                $"{WriteCallersVariableGuidance(name)} If the script means a function the Elsa 3 host registered: {Elsa3ExpressionRewriter.UndeclaredFunctionGuidance($"set{name}")}"));

        return Elsa3ExpressionParameterResolution.NotFound(Elsa3ExpressionRewriteIssue.HostFunctionMissing(
            $"set{name}",
            $"JavaScript calls 'set{name}', which an Elsa 4 script cannot call: it is not a function of the script itself, not an Elsa 4 built-in function and not a function registered on the Elsa 4 host.",
            Elsa3ExpressionRewriter.UndeclaredFunctionGuidance($"set{name}")));
    }

    /// <summary>
    /// The name Elsa 3's generated <c>get{name}</c>/<c>set{name}</c> read or wrote from the consumer, when the accessor it
    /// registered last was for a per-pass variable (#5873) or a name an enclosing container declares (#6321); null otherwise.
    /// </summary>
    private static string? ScopedAccessorName(ActivityProperty consumer, AccessorScope accessors, string name) =>
        accessors.AccessorName(consumer.Activity, declared => HasGeneratedAccessor(declared, name)) is { } declared &&
        (Elsa3LoopPassVariables.Names.Contains(declared) || accessors.ContainerVariables(consumer.Activity, declared).Count > 0)
            ? declared
            : null;

    /// <summary>Whether Elsa 3 generated <c>get{accessor}</c> / <c>set{accessor}</c> for a variable named <paramref name="declared"/>.</summary>
    private static bool HasGeneratedAccessor(string declared, string accessor) =>
        Elsa3JavaScriptNames.IsAccessorName(declared) &&
        Elsa3JavaScriptNames.Pascalize(declared).Equals(accessor, StringComparison.Ordinal);

    /// <summary>The Pascal-cased names of the definition's named activities, as Elsa 3 used them in output accessors.</summary>
    private static IReadOnlyList<string> ActivityAccessorNames(Elsa3Activity? root)
    {
        var names = new List<string>();
        Collect(root);
        return names;

        void Collect(Elsa3Activity? activity)
        {
            if (activity is null)
                return;
            if (!string.IsNullOrWhiteSpace(activity.Name))
                names.Add(Elsa3JavaScriptNames.Pascalize(activity.Name));
            foreach (var child in activity.Activities ?? [])
                Collect(child);
        }
    }

    /// <summary>Why a reusable workflow's undeclared name may have worked in Elsa 3 (#6321).</summary>
    private const string CallersVariable =
        "Elsa 3 ran a reusable workflow inside the workflow that uses it, so the name could reach a variable of that workflow. In Elsa 4 a reusable workflow sees only its own variables and inputs.";

    private static string ReadCallersVariableGuidance(string name) =>
        $"In Elsa 3, add an input '{name}' to this reusable workflow, set that input from the variable in each workflow that uses it, and run the migration again.";

    private static string WriteCallersVariableGuidance(string name) =>
        $"To change the variable, add an output '{name}' to this reusable workflow in Elsa 3, set that output instead, store it in the variable in each workflow that uses it, and run the migration again.";

    /// <summary>A reusable workflow's use of a variable it does not declare, which in Elsa 3 could be its caller's (#6321).</summary>
    private static Elsa3ExpressionParameterResolution MissingInReusable(Elsa3AmbientReference ambient) =>
        Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
            Elsa3ImportDiagnosticCodes.DanglingReference,
            $"The expression uses {AmbientSubject(ambient)}, but this reusable workflow declares no variable or input of that name. {CallersVariable}",
            $"{ReadCallersVariableGuidance(ambient.Name)} {WriteCallersVariableGuidance(ambient.Name)}",
            AmbientMetadata(ambient)));

    private static Elsa3ExpressionParameterResolution MissingAmbient(Elsa3AmbientReference ambient) =>
        Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
            Elsa3ImportDiagnosticCodes.DanglingReference,
            $"The expression reads {AmbientSubject(ambient)}, but the workflow has nothing of that name: it declares no such variable or input, and no activity gives such an output.",
            "In Elsa 3, correct the name in the expression, or add the missing variable or input to the workflow, and run the migration again. Before: 'getVariable(\"AcmeTotl\")' in a workflow with variable 'AcmeTotal'. After: 'getVariable(\"AcmeTotal\")'.",
            AmbientMetadata(ambient)));

    private static Dictionary<string, string> AmbientMetadata(Elsa3AmbientReference ambient) =>
        new(StringComparer.Ordinal) { [AmbientKindKey] = ambient.Kind.ToString(), [AmbientKeyKey] = ToStableKey(ambient.Name) };

    /// <summary>
    /// The metadata key naming the kind of ambient read a dangling-reference diagnostic is about; its AmbientKey
    /// is the key the read looked for.
    /// </summary>
    internal const string AmbientKindKey = "AmbientKind";

    /// <summary>The metadata key holding the output key an ambient activity-result read looked for.</summary>
    internal const string AmbientKeyKey = "AmbientKey";

    private static Elsa3ExpressionParameterResolution AmbiguousAmbient(Elsa3AmbientReference ambient) =>
        Elsa3ExpressionParameterResolution.Failure(new Elsa3ExpressionRewriteIssue(
            Elsa3ImportDiagnosticCodes.AmbiguousReference,
            $"The expression uses {AmbientSubject(ambient)}, and more than one thing in the workflow answers to that name, for example two variables, or a variable and an input, of the same name. The converter cannot tell which of them Elsa 3 used.",
            "In Elsa 3, rename one of them so that every name is used once, use the new name in the expressions that mean the renamed one, and run the migration again."));

    /// <summary>How a finding names what an expression read: by the kind of value and the name the expression used.</summary>
    private static string AmbientSubject(Elsa3AmbientReference ambient) => ambient.Kind switch
    {
        Elsa3AmbientReferenceKind.Variable => $"variable '{ambient.Name}'",
        Elsa3AmbientReferenceKind.WorkflowRequest => $"workflow input '{ambient.Name}'",
        Elsa3AmbientReferenceKind.ActivityResult => $"activity output '{ambient.Name}'",
        Elsa3AmbientReferenceKind.GeneratedAccessor => $"'get{ambient.Name}()'",
        Elsa3AmbientReferenceKind.GeneratedSetter => $"'set{ambient.Name}()'",
        _ => $"'{ambient.Name}'"
    };

    private static HashSet<string> FindCycleMemoryIds(
        Elsa3MemoryReferenceInventory inventory,
        IReadOnlyDictionary<string, Elsa3Variable[]> variablesById,
        IReadOnlyDictionary<string, Elsa3MemoryOccurrence[]> outputsByMemory,
        List<Elsa3MigrationDiagnostic> diagnostics,
        DiagnosticScope input)
    {
        var candidates = inventory.Occurrences
            .Where(occurrence => occurrence.Direction == Elsa3PropertyDirection.Input && occurrence.Expression is null)
            .Select(consumer =>
            {
                var producers = outputsByMemory.GetValueOrDefault(consumer.MemoryReferenceId) ?? [];
                return variablesById.ContainsKey(consumer.MemoryReferenceId) || producers.Length != 1
                    ? null
                    : new ReferenceEdge(producers[0], consumer);
            })
            .OfType<ReferenceEdge>()
            .Where(edge => edge.Producer.StructuralFrameId.Equals(edge.Consumer.StructuralFrameId, StringComparison.Ordinal))
            .ToArray();

        var cyclicIds = new HashSet<string>(StringComparer.Ordinal);
        ReferenceEdge? firstCycle = null;
        foreach (var edge in candidates)
        {
            if (!HasPath(edge.Consumer.ActivityNodeId, edge.Producer.ActivityNodeId, candidates))
                continue;
            cyclicIds.Add(edge.Consumer.MemoryReferenceId);
            firstCycle ??= edge;
        }

        if (firstCycle is not null)
        {
            var occurrence = firstCycle.Consumer;
            diagnostics.Add(CreateDiagnostic(
                input,
                occurrence,
                Elsa3ImportDiagnosticCodes.UnresolvableReferenceShape,
                $"The stored value with id '{occurrence.MemoryReferenceId}' is part of a circle: an activity reads the output of an activity that, directly or through other activities, reads its own output. The converter cannot decide which of them gives its value first.",
                "In Elsa 3, break the circle: let one of these activities read a variable that the workflow itself declares, and not the other activity's output directly. Then run the migration again.",
                occurrence.JsonPath,
                occurrence.MemoryReferenceId));
        }

        return cyclicIds;
    }

    private static bool HasPath(string start, string target, IReadOnlyCollection<ReferenceEdge> edges)
    {
        var pending = new Stack<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        pending.Push(start);
        while (pending.TryPop(out var node))
        {
            if (!seen.Add(node))
                continue;
            foreach (var edge in edges.Where(edge => edge.Producer.ActivityNodeId.Equals(node, StringComparison.Ordinal)))
            {
                if (edge.Consumer.ActivityNodeId.Equals(target, StringComparison.Ordinal))
                    return true;
                pending.Push(edge.Consumer.ActivityNodeId);
            }
        }
        return false;
    }

    /// <summary>
    /// A loop's current value read inside its body: Elsa 4 exposes it as the loop's scoped variable (<c>index</c>,
    /// <c>currentItem</c>, <c>currentIndex</c>) declared by the loop node.
    /// </summary>
    private static bool IsCarriedValue(Elsa3MemoryOccurrence producer, ActivityProperty consumer) =>
        (producer.StablePropertyKey.Equals("key:current-value", StringComparison.Ordinal) ||
         Elsa3LoopVariableReferencesRewrite.LoopVariableKeys.Contains(producer.StablePropertyKey)) &&
        consumer.ActivityPath.StartsWith($"{producer.ActivityPath}/", StringComparison.Ordinal);

    private static IEnumerable<ActivityProperty> CollectProperties(
        Elsa3Activity root,
        Elsa3MemoryReferenceInventory inventory,
        IReadOnlyDictionary<Elsa3Activity, string>? jsonPaths,
        Func<Elsa3Activity, string, string> sourceNameOf)
    {
        var nodes = inventory.Nodes.ToDictionary(node => node.ActivityNodeId, StringComparer.Ordinal);
        return Visit(root, "$.root");

        IEnumerable<ActivityProperty> Visit(Elsa3Activity activity, string jsonPath)
        {
            var nodeId = !string.IsNullOrWhiteSpace(activity.NodeId) ? activity.NodeId : activity.Id;
            var node = nodes[nodeId];
            foreach (var (propertyName, value) in activity.AdditionalProperties.ToArray())
            {
                var propertyPath = $"{jsonPath}{FormatJsonProperty(sourceNameOf(activity, propertyName))}";
                var occurrences = inventory.Occurrences
                    .Where(occurrence => occurrence.ActivityNodeId.Equals(nodeId, StringComparison.Ordinal) &&
                                         occurrence.JsonPath.Equals($"{propertyPath}.memoryReference", StringComparison.Ordinal))
                    .ToArray();
                var inputContract = inventory.PropertyContracts.FirstOrDefault(contract =>
                    contract.Direction == Elsa3PropertyDirection.Input &&
                    contract.ActivityNodeId.Equals(nodeId, StringComparison.Ordinal) &&
                    contract.PropertyName.Equals(propertyName, StringComparison.OrdinalIgnoreCase));
                TryReadTypedValue(value, out var memoryId, out var expression);
                var directInput = TryReadDirectInput(value);
                var stablePropertyKey = occurrences
                    .FirstOrDefault(occurrence => occurrence.Direction == Elsa3PropertyDirection.Input)?.StablePropertyKey
                    ?? occurrences.FirstOrDefault()?.StablePropertyKey
                    ?? inputContract?.StablePropertyKey
                    ?? ToStableKey(sourceNameOf(activity, propertyName));
                yield return new ActivityProperty(
                    activity,
                    nodeId,
                    node.ActivityPath,
                    node.StructuralFrameId,
                    propertyName,
                    stablePropertyKey,
                    propertyPath,
                    value,
                    memoryId,
                    expression,
                    directInput,
                    inputContract,
                    occurrences);
            }

            var children = activity.Activities ?? [];
            for (var index = 0; index < children.Count; index++)
            {
                foreach (var property in Visit(children[index], jsonPaths?.GetValueOrDefault(children[index]) ?? $"{jsonPath}.activities[{index}]"))
                    yield return property;
            }
        }
    }

    private static void TryReadTypedValue(JsonElement value, out string? memoryId, out Elsa3Expression? expression)
    {
        memoryId = null;
        expression = null;
        if (value.ValueKind != JsonValueKind.Object)
            return;
        if (value.TryGetProperty("memoryReference", out var memory) &&
            memory.ValueKind == JsonValueKind.Object &&
            memory.TryGetProperty("id", out var id))
            memoryId = id.ValueKind == JsonValueKind.String ? id.GetString() : string.Empty;
        if (value.TryGetProperty("expression", out var expressionElement) &&
            expressionElement.ValueKind == JsonValueKind.Object &&
            expressionElement.TryGetProperty("type", out var type) &&
            type.ValueKind == JsonValueKind.String &&
            expressionElement.TryGetProperty("value", out var expressionValue) &&
            expressionValue.ValueKind == JsonValueKind.String)
        {
            expression = new Elsa3Expression
            {
                Type = type.GetString() ?? string.Empty,
                Value = expressionValue.GetString() ?? string.Empty,
            };
        }
    }

    private static DirectInputBinding? TryReadDirectInput(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("expression", out var expression) ||
            expression.ValueKind != JsonValueKind.Object ||
            !expression.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String ||
            !string.Equals(type.GetString(), "Input", StringComparison.OrdinalIgnoreCase))
            return null;

        if (!expression.TryGetProperty("value", out var input) ||
            input.ValueKind != JsonValueKind.Object ||
            !input.TryGetProperty("name", out var name) ||
            name.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(name.GetString()))
            return new DirectInputBinding(null);

        return new DirectInputBinding(name.GetString());
    }

    /// <summary>
    /// The result type a lowered expression declares. Publication requires it to equal the member's type verbatim. A JSON
    /// member (<c>JsonElement</c>, <c>Object</c>, <c>Any</c>) accepts any expression value, so the expression declares
    /// the member's own type, for every activity (spec 256: an Elsa 3 <c>Object</c> response body binds Elsa 4's
    /// <c>JsonElement?</c>). <see cref="DropsTypedConversion"/> has already refused a script with a typed declaration
    /// there, so no Elsa 3 conversion is lost. A dictionary member (<c>WriteHttpResponse.Headers</c>,
    /// <c>DispatchWorkflow.Inputs</c>) declares its own type when the Elsa 3 declaration, in its Elsa 4 shape, fits it
    /// (#5790): <c>HttpHeaders</c> is a dictionary of string arrays, <c>ObjectDictionary</c> and <c>Object</c> are
    /// dynamic, and Elsa 4 converts the script's value into the member at run time, as Elsa 3 did. A list or array member
    /// does the same when the declared element type fits it (#6310): an Elsa 3 <c>String[]</c> binds Elsa 4's
    /// <c>List&lt;String&gt;</c>, both a JSON array of strings. A <c>Uri</c> member (<c>SendHttpRequest.Url</c>) declares
    /// its own type when Elsa 3 declared <c>Uri</c>, <c>String</c> or no particular type (#6419, #6424): the script returns the address as text, and
    /// Elsa 4 turns that text into the URI at run time, as Elsa 3 did. Any other typed member
    /// keeps the declared Elsa 3 type, so publication still refuses a real mismatch.
    /// A Liquid template that a Set Variable writes into a String variable declares String: a template always gives
    /// text, so there is nothing to convert (any other expression into a typed variable is refused before this,
    /// <see cref="TypedSetFromExpression"/>).
    /// </summary>
    private static TypeReference ExpressionResultType(ActivityProperty property, AccessorScope accessors)
    {
        if (TypedSetTarget(property, accessors) is { } variableType && IsLiquidIntoString(property, variableType))
            return variableType;
        if (property.InputContract?.Type is not { } member)
            return ReadType(property.Value);

        if (IsUntyped(member, SimpleName(member.Alias)))
            return member;
        if (member.CollectionKind == CollectionKind.Single && SimpleName(member.Alias) == "Uri" &&
            ReadType(property.Value) is { CollectionKind: CollectionKind.Single } declared &&
            (IsUntyped(declared, declared.Alias) || declared.Alias.ToUpperInvariant() is "URI" or "STRING"))
            return member;
        return member.CollectionKind != CollectionKind.Single && TypesMatch(ReadNormalizedType(property.Value), member)
            ? member
            : ReadType(property.Value);
    }

    /// <summary>The type of the variable a Set Variable value is written to, when that variable is typed.</summary>
    private static TypeReference? TypedSetTarget(ActivityProperty property, AccessorScope accessors) =>
        property.PropertyName.Equals(Elsa3.Mapping.Resolution.Elsa3IntrinsicContracts.ValueKey, StringComparison.OrdinalIgnoreCase) &&
        accessors.SetValueTypes.TryGetValue(property.Activity, out var variableType) &&
        !IsUntyped(variableType, SimpleName(variableType.Alias))
            ? variableType
            : null;

    private static bool IsLiquidIntoString(ActivityProperty property, TypeReference variableType) =>
        property.Expression is { } expression && expression.Type.Equals("Liquid", StringComparison.OrdinalIgnoreCase) &&
        variableType is { CollectionKind: CollectionKind.Single } && SimpleName(variableType.Alias) == "String";

    /// <summary>
    /// A Set Variable that writes a typed variable from an expression. Elsa 3 declares the value <c>Object</c> whatever
    /// the variable's type and converted what the expression gave to the variable's type when it stored it
    /// (<c>Variable.Set</c> parses the value). Elsa 4 does not convert on a write: the Set is pinned to the variable's
    /// type and its expression has to declare that type, which an Elsa 3 expression does not. Converting would mean
    /// choosing how the value is converted, so it is refused here, at the activity, with the change to make in Elsa 3.
    /// </summary>
    private static (string Message, string Guidance) TypedSetFromExpression(ActivityProperty property, TypeReference variableType, string name)
    {
        var type = variableType.CollectionKind == CollectionKind.Single ? variableType.Alias : $"{variableType.Alias} ({variableType.CollectionKind})";
        var language = property.Expression!.Type;
        return (
            $"Set Variable writes variable '{name}' of type {type} from a {language} expression. Elsa 3 converted whatever the expression gave to {type} when it stored it. " +
            $"Elsa 4 does not convert on a write: a {type} variable is set only from an expression that declares {type}, and an Elsa 3 expression declares no type.",
            $"In Elsa 3, change the type of variable '{name}' from {type} to Object and run the migration again; the Set Variable activity and its expression stay as they are. " +
            "When you change the exported JSON by hand and not in the designer: the type is the 'typeName' of the variable in the workflow's 'variables' list, and every Set Variable activity that writes the variable holds a copy of it in its own 'variable' object; change both. " +
                        "Before: variable 'AcmeTotal' of type String, set from 'return acmeOrder.total;' (Elsa 3 stored the number 12.5 as the text '12.5'). " +
            "After: variable 'AcmeTotal' of type Object, set from the same script (the variable holds the number 12.5). " +
            $"Check {CheckCount(type)} things, because the variable now holds exactly what the expression gives, in Elsa 3 as well. First, what the expression gives: when that already is a {type} value, nothing changes. " +
            $"When it is something else and a reader needs the {type} form, make the expression produce it, for example 'return String(acmeOrder.total);', 'return Number(acmeText);' or 'return JSON.stringify(acmeOrder);'. " +
            $"Second, every reader of '{name}' (scripts, activity inputs, workflow outputs): each must work with the value as the expression gives it. An activity input of type String, number or Boolean that is bound straight to the variable has to read it through a JavaScript expression that makes that type, for example 'String(getAcmeTotal())'; the migration reports such an input when it finds one." +
            TypedDefaultCheck(name, type));
    }

    /// <summary>How many checks the guidance lists: the default-value check is the third, and a String variable has none.</summary>
    private static string CheckCount(string type) => TypedDefaultCheck(string.Empty, type).Length == 0 ? "two" : "three";

    /// <summary>
    /// What a variable's default value becomes when its type changes to Object: Elsa 3 read the default text as the
    /// declared type, and an Object variable keeps the text. A String variable's default is text either way.
    /// </summary>
    private static string TypedDefaultCheck(string name, string type) => StringComparer.OrdinalIgnoreCase.Equals(type, "String")
        ? string.Empty
        : $" Third, the default value of '{name}', when it has one: Elsa 3 read the default text as a {type} value (the text 'False' as the Boolean false, the text '0' as the number 0). " +
          "In an Object variable the default is that text itself, and a script treats the text 'False' as true. " +
          $"Unless every path writes '{name}' before it is read, clear the default and give the start value with a Set Variable that runs before anything reads the variable: place it before the workflow's first activity, or directly after the trigger when the workflow starts with one (a trigger has to stay first). Its JavaScript value is the real value ('return false;', 'return 0;').";

    private static TypeReference ReadType(JsonElement value)
    {
        if (!value.TryGetProperty("typeName", out var typeName) || typeName.ValueKind != JsonValueKind.String)
            return new TypeReference(TypeAliasConvention.AnyAlias);
        var alias = typeName.GetString() ?? TypeAliasConvention.AnyAlias;
        var comma = alias.IndexOf(',');
        if (comma >= 0)
            alias = alias[..comma];
        var dot = alias.LastIndexOf('.');
        if (dot >= 0)
            alias = alias[(dot + 1)..];
        return new TypeReference(alias);
    }

    /// <summary>
    /// The declared Elsa 3 type in the Elsa 4 shape normalization has already put the value in (spec 248 R-4): Elsa 3's
    /// generic list syntax (<c>List&lt;String&gt;</c>) is a list of its element, and the Elsa 3 names below are what
    /// their Elsa 4 member holds. <c>HttpStatusCode</c> is an integer because the narrowed contract (R5) turned a status
    /// name into its number and refused an expression declared as the enum.
    /// </summary>
    private static TypeReference ReadNormalizedType(JsonElement value)
    {
        if (value.TryGetProperty("typeName", out var typeName) && typeName.ValueKind == JsonValueKind.String &&
            typeName.GetString() is { } token && token.IndexOf('<') is var open and > 0 && token.EndsWith('>') &&
            SimpleName(token[..open]) is "List" or "IList" or "ICollection" or "IEnumerable" or "IReadOnlyList" or "IReadOnlyCollection" &&
            token[(open + 1)..^1] is var element && element.IndexOfAny([',', '<']) < 0)
            return new TypeReference(SimpleName(element), CollectionKind.List);

        // Elsa 3's array syntax (String[], Object[]) is an array of its element (#6310).
        if (value.TryGetProperty("typeName", out var arrayName) && arrayName.ValueKind == JsonValueKind.String &&
            arrayName.GetString() is { } arrayToken && arrayToken.IndexOf(',') is var assembly &&
            (assembly >= 0 ? arrayToken[..assembly] : arrayToken).Trim() is var arrayType &&
            arrayType.EndsWith("[]", StringComparison.Ordinal) && arrayType[..^2] is { Length: > 0 } arrayElement &&
            arrayElement.IndexOfAny(['[', '<', '`']) < 0)
            return new TypeReference(SimpleName(arrayElement), CollectionKind.Array);

        var declared = ReadType(value);
        return Elsa3TypeShapes.GetValueOrDefault(declared.Alias) ?? declared;
    }

    /// <summary>The declared Elsa 3 type as the author wrote it, with array syntax spelled out (<c>String[]</c>).</summary>
    private static string DeclaredTypeName(JsonElement value) =>
        ReadNormalizedType(value) is { CollectionKind: CollectionKind.Array } array ? array.ToDisplayString() : ReadType(value).Alias;

    private static readonly IReadOnlyDictionary<string, TypeReference> Elsa3TypeShapes = new Dictionary<string, TypeReference>(StringComparer.Ordinal)
    {
        ["HttpStatusCode"] = new("Int32"),
        // A dictionary of string arrays, named in full (spec 1228 FR-022), as WriteHttpResponse.Headers declares it.
        ["HttpHeaders"] = new("String", CollectionKind.Dictionary, new TypeReference("String", CollectionKind.Array)),
        // A dictionary of any JSON value: Any, the dynamic kind (spec 1228 FR-019).
        ["ObjectDictionary"] = new(TypeAliasConvention.AnyAlias, CollectionKind.Dictionary),
    };

    /// <summary>
    /// Whether a value of type <paramref name="value"/> may bind a member of type <paramref name="member"/>. An array and
    /// a list of the same element are one JSON array, so they match each other (#6310). Aliases are
    /// compared by simple name (Elsa 3 writes <c>String</c>, the catalog <c>System.String</c> or
    /// <c>System.Text.Json.JsonElement?</c>). An untyped side (<c>Object</c>, <c>JsonElement</c>, <c>Any</c>) matches
    /// anything, or any element of the same collection kind, and a String value may bind a scalar member, which Elsa 4
    /// converts from text (a URI, a number, an enum).
    /// </summary>
    private static bool TypesMatch(TypeReference value, TypeReference member)
    {
        var valueName = SimpleName(value.Alias);
        var memberName = SimpleName(member.Alias);
        if (IsUntyped(value, valueName) || IsUntyped(member, memberName))
            return true;
        if ((IsUntypedName(valueName) || IsUntypedName(memberName)) && KindsMatch(value.CollectionKind, member.CollectionKind))
            return true;
        if (valueName.Equals("String", StringComparison.OrdinalIgnoreCase) &&
            value.CollectionKind == CollectionKind.Single &&
            member.CollectionKind == CollectionKind.Single)
            return true;
        return valueName.Equals(memberName, StringComparison.OrdinalIgnoreCase) && KindsMatch(value.CollectionKind, member.CollectionKind) &&
               ElementsMatch(value.Element, member.Element);
    }

    private static bool KindsMatch(CollectionKind value, CollectionKind member) =>
        value == member || value is CollectionKind.Array or CollectionKind.List && member is CollectionKind.Array or CollectionKind.List;

    /// <summary>
    /// Spec 1228 US6 (FR-023, FR-024, research R-5), extended to every untyped producer by #4898: an untyped activity
    /// result bound to a boolean, string or number input. Elsa 3 coerced whatever the producer returned
    /// (<c>ObjectConverter.ConvertTo</c>: <c>"true"</c> and <c>1</c> became <c>true</c>, a fraction was rounded into an
    /// integer, a number became text); Elsa 4 converts only a value of the matching kind and refuses the rest at run time.
    /// So the binding is kept only when the kind is known to match (a script's source shows it, or the producer is a For
    /// loop, whose index is an Int32 in Elsa 4), and refused at import otherwise. Null when the binding is not such a case or is kept.
    /// </summary>
    private static (string Message, string Guidance)? UntypedResultRefusal(
        IReadOnlyList<ActivityProperty> properties,
        Elsa3MemoryOccurrence producer,
        TypeReference producerType,
        ActivityProperty consumer) =>
        IsUntyped(producerType, SimpleName(producerType.Alias)) ? ResultRefusal(properties, producer, consumer) : null;

    /// <summary>
    /// The same check for an untyped workflow variable an activity captures its result into (#4898): the read gets
    /// whatever the producer wrote, as Elsa 3 coerced it into the input. Only a producer whose own output is untyped (or
    /// a For loop's index) is checked: a typed output keeps its kind through the variable. The first refused producer
    /// refuses the read. A variable only Set Variable writes is not an untyped result. A typed variable is not checked
    /// either (Elsa 3 converted the value when it wrote it), except for a loop's value: Elsa 4 reads the loop's own
    /// variable there, not the typed one, so the conversion Elsa 3 made on capture does not happen.
    /// </summary>
    private static (string Message, string Guidance)? CapturedResultRefusal(
        IReadOnlyList<ActivityProperty> properties,
        Elsa3MemoryReferenceInventory inventory,
        Elsa3Variable variable,
        IEnumerable<Elsa3MemoryOccurrence> producers,
        ActivityProperty consumer)
    {
        if (variable.IsArray)
            return null;
        // Elsa 3 declares a variable with no type as Object; an assembly-qualified name is read by its type part.
        var typed = !string.IsNullOrWhiteSpace(variable.TypeName) && !IsUntypedName(SimpleName(variable.TypeName.Split(',')[0]));
        return producers
            .Where(producer => !typed || IsLoopVariable(producer))
            .Where(producer => IsForLoop(properties, producer) || inventory.PropertyContracts.FirstOrDefault(contract =>
                contract.Direction == Elsa3PropertyDirection.Output &&
                contract.ActivityNodeId.Equals(producer.ActivityNodeId, StringComparison.Ordinal) &&
                contract.StablePropertyKey.Equals(producer.StablePropertyKey, StringComparison.Ordinal)) is { } contract &&
                IsUntyped(contract.Type, SimpleName(contract.Type.Alias)))
            .Select(producer => ResultRefusal(properties, producer, consumer))
            .FirstOrDefault(refusal => refusal is not null);
    }

    private static string? ProducerActivityType(IReadOnlyList<ActivityProperty> properties, Elsa3MemoryOccurrence producer) =>
        properties.FirstOrDefault(property => property.ActivityNodeId.Equals(producer.ActivityNodeId, StringComparison.Ordinal))
            ?.Activity.Type;

    private static bool IsForLoop(IReadOnlyList<ActivityProperty> properties, Elsa3MemoryOccurrence producer) =>
        ProducerActivityType(properties, producer) == "Elsa.For";

    private static (string Message, string Guidance)? ResultRefusal(
        IReadOnlyList<ActivityProperty> properties,
        Elsa3MemoryOccurrence producer,
        ActivityProperty consumer)
    {
        var target = consumer.InputContract!.Type;
        if (target.CollectionKind != CollectionKind.Single ||
            Elsa3ScriptResultKinds.ScalarTarget(SimpleName(target.Alias)) is not { } scalar)
            return null;

        var producerType = ProducerActivityType(properties, producer);
        var reads = $"Input '{consumer.PropertyName}' ({target.Alias}) of activity '{consumer.ActivityNodeId}' reads";

        if (producerType == "Elsa.RunJavaScript")
        {
            var script = properties.FirstOrDefault(property =>
                property.ActivityNodeId.Equals(producer.ActivityNodeId, StringComparison.Ordinal) &&
                property.PropertyName.Equals("script", StringComparison.OrdinalIgnoreCase))?.Expression;
            var kind = script is { Type: var type, Value: { } source } && type.Equals("Literal", StringComparison.OrdinalIgnoreCase)
                ? Elsa3ScriptResultKinds.Infer(source)
                : Elsa3ScriptResultKind.Unknown;
            if (Elsa3ScriptResultKinds.Fits(kind, scalar))
                return null;
            return ($"{reads} the untyped result of activity '{producer.ActivityNodeId}', which returns " +
                    $"{Elsa3ScriptResultKinds.Describe(kind)}. {Elsa3ScriptResultKinds.Difference(scalar)}.",
                Elsa3ScriptResultKinds.Guidance(scalar));
        }

        // A For loop's current value is its index: an Int32 in Elsa 4, which widens safely only into an Int32, an Int64 or
        // a Decimal input. Elsa 3 converted it into anything, text included.
        if (producerType == "Elsa.For")
        {
            if (SimpleName(target.Alias) is "Int32" or "int" or "Int64" or "long" or "Decimal" or "decimal")
                return null;
            return ($"{reads} the current index of loop '{producer.ActivityNodeId}', an Int32 in Elsa 4. Elsa 3 converted it " +
                    $"into any input; Elsa 4 widens an Int32 safely only into an Int32, Int64 or Decimal input, so the read could fail at run time.",
                scalar is Elsa3ScalarTarget.Boolean or Elsa3ScalarTarget.String
                    ? Elsa3ScriptResultKinds.ReadGuidance(scalar)
                    : "Use an Int32, Int64 or Decimal input, or bind the input to a JavaScript expression that reads the index, before import.");
        }

        var what = producerType switch
        {
            "Elsa.ForEach" or "Elsa.ParallelForEach" => $"the current item of loop '{producer.ActivityNodeId}'",
            "Elsa.Event" => $"the payload of event '{producer.ActivityNodeId}'",
            "Elsa.HttpEndpoint" => $"request data captured by HTTP endpoint '{producer.ActivityNodeId}'",
            "Elsa.SendHttpRequest" => $"response data captured by HTTP request '{producer.ActivityNodeId}'",
            _ => $"the untyped result of activity '{producer.ActivityNodeId}'"
        };
        return ($"{reads} {what}, whose kind the definition does not show. {Elsa3ScriptResultKinds.ReadDifference(scalar)}.",
            Elsa3ScriptResultKinds.ReadGuidance(scalar));
    }

    // The nested element of a collection of collections (spec 1228 FR-022), compared by simple name like the alias.
    private static bool ElementsMatch(TypeReference? value, TypeReference? member) =>
        value is null || member is null
            ? value is null && member is null
            : SimpleName(value.Alias).Equals(SimpleName(member.Alias), StringComparison.OrdinalIgnoreCase) &&
              value.CollectionKind == member.CollectionKind &&
              ElementsMatch(value.Element, member.Element);

    /// <summary>
    /// Whether the property's declared value may bind the member. A literal must also parse as the member's scalar type
    /// when that type is a number, boolean, time span, GUID or date; other literals (an enum name, a URI) are text
    /// Elsa 4 converts.
    /// </summary>
    private static bool ValueFits(ActivityProperty property, TypeReference member)
    {
        var declared = ReadNormalizedType(property.Value);
        if (property.Expression is null ||
            !property.Expression.Type.Equals("Literal", StringComparison.OrdinalIgnoreCase) ||
            !SimpleName(declared.Alias).Equals("String", StringComparison.OrdinalIgnoreCase) ||
            declared.CollectionKind != CollectionKind.Single ||
            member.CollectionKind != CollectionKind.Single)
            return TypesMatch(declared, member);

        var text = property.Expression.Value;
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        return SimpleName(member.Alias) switch
        {
            "Int16" or "Int32" or "Int64" or "Byte" => long.TryParse(text, System.Globalization.NumberStyles.Integer, invariant, out _),
            "Single" or "Double" or "Decimal" => decimal.TryParse(text, System.Globalization.NumberStyles.Number, invariant, out _),
            "Boolean" => bool.TryParse(text, out _),
            "TimeSpan" => TimeSpan.TryParse(text, invariant, out _),
            "Guid" => Guid.TryParse(text, out _),
            "DateTime" or "DateTimeOffset" => DateTimeOffset.TryParse(text, invariant, System.Globalization.DateTimeStyles.None, out _),
            _ => TypesMatch(declared, member)
        };
    }

    /// <summary>
    /// Spec 256 FR-013: whether a script bound to a JSON member (<c>JsonElement</c>, <c>Object</c>, <c>Any</c>) carries a
    /// typed Elsa 3 declaration. Elsa 3 converted the script's result to that type (<c>Int32</c> turns <c>"5"</c> into
    /// 5); the JSON member takes the value as the script returns it, so the conversion would be lost silently. An untyped
    /// declaration, or a collection or dictionary of untyped values, involves no conversion. Literals, variables and
    /// object values are data, not scripts.
    /// </summary>
    private static bool DropsTypedConversion(ActivityProperty property, TypeReference member)
    {
        if (property.Expression is not { } expression ||
            expression.Type.Equals("Literal", StringComparison.OrdinalIgnoreCase) ||
            expression.Type.Equals("Object", StringComparison.OrdinalIgnoreCase) ||
            expression.Type.Equals("Secret", StringComparison.OrdinalIgnoreCase) ||
            expression.Type.Equals("Variable", StringComparison.OrdinalIgnoreCase) ||
            !IsUntyped(member, SimpleName(member.Alias)))
            return false;

        var declared = SimpleName(ReadNormalizedType(property.Value).Alias);
        return !IsUntypedName(declared) && declared is not ("IDictionary" or "Dictionary" or "JsonObject" or "JsonArray");
    }

    private static bool IsUntyped(TypeReference type, string simpleName) =>
        type.CollectionKind == CollectionKind.Single && IsUntypedName(simpleName);

    private static bool IsUntypedName(string simpleName) =>
        simpleName is "Object" or "object" or "JsonElement" or "JsonNode" or "Any" or "ExpandoObject";

    private static string SimpleName(string alias)
    {
        var name = alias.Trim().TrimEnd('?');
        var generic = name.IndexOfAny(['`', '<']);
        if (generic >= 0)
            name = name[..generic];
        var dot = name.LastIndexOf('.');
        return dot >= 0 ? name[(dot + 1)..] : name;
    }

    private static JsonElement StripMemoryReference(JsonElement value)
        => Elsa3TypedValues.WithoutMemoryReference(value);

    private static JsonElement CreateArgument(JsonElement original, string expressionType, JsonElement expressionValue)
        => Elsa3TypedValues.WithExpression(original, expressionType, expressionValue, removeMemoryReference: true);

    /// <summary>The names a variable and an input of the workflow share, compared as the converter resolves both.</summary>
    private static IReadOnlyList<string> SharedVariableInputNames(Elsa3WorkflowDefinition definition) =>
        definition.Variables
            .Select(variable => variable.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name) &&
                           definition.Inputs.Any(input => string.Equals(input.Name, name, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static Elsa3MigrationDiagnostic CreateDiagnostic(
        DiagnosticScope input,
        ActivityProperty property,
        string code,
        string message,
        string guidance,
        string path,
        string? memoryReferenceId = null,
        Elsa3MigrationDiagnosticSeverity severity = Elsa3MigrationDiagnosticSeverity.Error,
        IReadOnlyDictionary<string, string>? metadata = null) =>
        CreateDiagnostic(
            input,
            property.ActivityNodeId,
            property.ActivityPath,
            property.StablePropertyKey,
            code,
            message,
            guidance,
            path,
            memoryReferenceId,
            severity,
            metadata);

    private static Elsa3MigrationDiagnostic CreateDiagnostic(
        DiagnosticScope input,
        Elsa3MemoryOccurrence occurrence,
        string code,
        string message,
        string guidance,
        string path,
        string? memoryReferenceId = null) =>
        CreateDiagnostic(
            input,
            occurrence.ActivityNodeId,
            occurrence.ActivityPath,
            occurrence.StablePropertyKey,
            code,
            message,
            guidance,
            path,
            memoryReferenceId);

    private static Elsa3MigrationDiagnostic CreateDiagnostic(
        DiagnosticScope input,
        string activityNodeId,
        string activityPath,
        string stablePropertyKey,
        string code,
        string message,
        string guidance,
        string path,
        string? memoryReferenceId,
        Elsa3MigrationDiagnosticSeverity severity = Elsa3MigrationDiagnosticSeverity.Error,
        IReadOnlyDictionary<string, string>? extra = null)
    {
        var metadata = input.Metadata.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        // A component issue names its component as data (spec 1237 FR-016a); the location keys below are the lowerer's own.
        foreach (var (key, value) in extra ?? new Dictionary<string, string>())
            metadata[key] = value;
        metadata["DefinitionId"] = input.DefinitionId;
        metadata["ActivityNodeId"] = activityNodeId;
        metadata["ActivityPath"] = activityPath;
        metadata["StablePropertyKey"] = stablePropertyKey;
        if (memoryReferenceId is not null)
            metadata["MemoryReferenceId"] = memoryReferenceId;

        return new Elsa3MigrationDiagnostic(
            severity,
            code,
            message,
            path,
            guidance,
            metadata);
    }

    internal static string ToStableKey(string name)
    {
        var kebab = string.Concat(name.Select((character, index) =>
            index > 0 && char.IsUpper(character)
                ? $"-{char.ToLowerInvariant(character)}"
                : char.ToLowerInvariant(character).ToString()));
        return $"key:{kebab}";
    }

    private static string FormatJsonProperty(string propertyName)
    {
        if (propertyName.Length > 0 &&
            (char.IsLetter(propertyName[0]) || propertyName[0] is '_' or '$') &&
            propertyName.Skip(1).All(character => char.IsLetterOrDigit(character) || character is '_' or '$'))
            return $".{propertyName}";
        var escaped = propertyName.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("'", "\\'", StringComparison.Ordinal);
        return $"['{escaped}']";
    }

    private sealed record ActivityProperty(
        Elsa3Activity Activity,
        string ActivityNodeId,
        string ActivityPath,
        string StructuralFrameId,
        string PropertyName,
        string StablePropertyKey,
        string JsonPath,
        JsonElement Value,
        string? MemoryReferenceId,
        Elsa3Expression? Expression,
        DirectInputBinding? DirectInput,
        Elsa3PropertyContract? InputContract,
        IReadOnlyList<Elsa3MemoryOccurrence> Occurrences);

    private sealed record DirectInputBinding(string? Name);

    /// <summary>The caller's diagnostic metadata (input kind, source name, plan item, …) and the definition id.</summary>
    private sealed record DiagnosticScope(IReadOnlyDictionary<string, string> Metadata, string DefinitionId);

    private sealed record ReferenceEdge(Elsa3MemoryOccurrence Producer, Elsa3MemoryOccurrence Consumer);

    /// <summary>What decides which Elsa 3 generated accessors exist: the run mode and the named activities.</summary>
    private sealed record AccessorScope(bool IsReusable, IReadOnlyList<string> ActivityNames)
    {
        /// <summary>The name of the variable each Set Variable activity writes.</summary>
        public IReadOnlyDictionary<Elsa3Activity, string> SetVariableNames { get; init; } =
            new Dictionary<Elsa3Activity, string>(ReferenceEqualityComparer.Instance);

        /// <summary>The type of the variable each Set Variable activity writes.</summary>
        public IReadOnlyDictionary<Elsa3Activity, TypeReference> SetValueTypes { get; init; } =
            new Dictionary<Elsa3Activity, TypeReference>(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// The names an Elsa 4 script can read from a node besides the workflow's variables, nearest scope first, with the
        /// node that declares each (spec 1222 FR-031): enclosing loops' iteration values and containers' variables. Elsa 4
        /// resolves a script's variable name nearest scope first, so such a name shadows a workflow variable.
        /// </summary>
        public Func<Elsa3Activity, IReadOnlyList<(string Name, string ScopeNodeId)>> AncestorScopeNames { get; init; } = _ => [];

        /// <summary>The variables of a name on the nearest container around a node that declares one, with that container (#6321).</summary>
        public Func<Elsa3Activity, string, IReadOnlyList<(string ScopeNodeId, Elsa3Variable Variable)>> ContainerVariables { get; init; } = (_, _) => [];

        /// <summary>What an Elsa 3 by-name read of a loop's per-pass variable from a node reached (#5873).</summary>
        public Func<Elsa3Activity, string, Elsa3PassRead> PassRead { get; init; } = (_, name) => Elsa3PassRead.None(name);

        /// <summary>The per-pass variables a computed name could reach from a node (#5873).</summary>
        public Func<Elsa3Activity, IReadOnlyList<Elsa3PassRead>> PassReachable { get; init; } = _ => [];

        /// <summary>The variable name Elsa 3's generated accessor matching a predicate read from a node; null when none is in scope.</summary>
        public Func<Elsa3Activity, Func<string, bool>, string?> AccessorName { get; init; } = (_, _) => null;
        public Action<Elsa3Activity, IReadOnlyList<string>?, bool, bool>? ObserveScriptOutcomes { get; init; }

        /// <summary>
        /// Workflow variables an Elsa 3 ExecuteWorkflow captured its wrapped result into (spec 1245 FR-010): variable id to
        /// the capturing node's id. Their reads are rewritten to the Elsa 4 value they stood for.
        /// </summary>
        public IReadOnlyDictionary<string, string> WrappedResults { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Memory slots whose capture of a lost output was dropped (#6418): slot id to the capturing node's id. Elsa 4
        /// writes nothing into them, so every read is refused.
        /// </summary>
        public IReadOnlyDictionary<string, string> DroppedCaptures { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// For each capturing node in <see cref="DroppedCaptures"/>: how many other activities write the same slot. With
        /// any, which write a use sees is not decided here, and the refusal of the use says so.
        /// </summary>
        public IReadOnlyDictionary<string, int> DroppedOtherWriters { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>The names of the workflow variables in <see cref="DroppedCaptures"/>, as declared.</summary>
        public IReadOnlyList<string> DroppedVariableNames { get; init; } = [];

        /// <summary>The names of the variables in <see cref="WrappedResults"/>, as declared.</summary>
        public IReadOnlyList<string> WrappedVariableNames { get; init; } = [];

        /// <summary>The ids and names of the capturing ExecuteWorkflow nodes, as a Liquid <c>Output</c> root names them.</summary>
        public IReadOnlySet<string> WrappedNodeNames { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// For the correlation function of a bulk dispatch's generated Dispatch node: the bulk node and the item key Elsa 3
        /// generated its accessor for (spec 1242 FR-015); null for any other property.
        /// </summary>
        public Func<ActivityProperty, (string BulkNodeId, string ItemKey)?> BulkDispatchItem { get; init; } = _ => null;

        /// <summary>Whether a node is inside a converted bulk dispatch branch (spec 1242 FR-019).</summary>
        public Func<Elsa3Activity, bool> InBulkDispatchBranch { get; init; } = _ => false;
    }

}
