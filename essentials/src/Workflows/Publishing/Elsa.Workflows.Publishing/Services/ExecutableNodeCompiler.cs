using Elsa.Expressions.JavaScript.Core.Contracts;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.Validations.Services;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Background;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Publishing.Core.Models;
using Contracts = Elsa.Activities;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Compiles the authored activity tree into the executable node tree.
/// Extracted from <see cref="WorkflowExecutableCompiler"/> (#418): the compiler resolves the source and
/// assembles the artifact, while node, child-slot and structure compilation live here.
/// Consumes the single-walk <see cref="ActivityTreeProjection"/> so children are never re-projected.
/// </summary>
public sealed class ExecutableNodeCompiler(
    IActivityStructureService activityStructureService,
    IWellKnownTypeRegistry wellKnownTypeRegistry,
    RuntimeInputBindingCompiler inputBindingCompiler,
    RuntimeOutputCaptureCompiler outputCaptureCompiler,
    ValueConversionPlanResolver? conversionPlanResolver = null,
    ScriptVariableReadResolver? scriptVariableReadResolver = null,
    IJavaScriptScriptOutcomeAnalyzer? scriptOutcomeAnalyzer = null)
{
    internal ExecutableNodeCompiler WithInputBindingCompiler(RuntimeInputBindingCompiler compiler) =>
        new(activityStructureService, wellKnownTypeRegistry, compiler, outputCaptureCompiler,
            conversionPlanResolver, scriptVariableReadResolver, scriptOutcomeAnalyzer) { _workflowOutputTypes = _workflowOutputTypes, InstalledRegistry = InstalledRegistry };

    internal Contracts.IActivityRegistry? InstalledRegistry { get; set; }

    /// <summary>
    /// The scoped-variable visibility of one compilation, iteration scopes included, kept per tree projection so the
    /// recursive node compilation reads it without threading it through every call (spec 1222 FR-001, FR-004a).
    /// </summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ActivityTreeProjection, ScopedVariableVisibility> ReadVisibility = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ActivityTreeProjection, Elsa.Expressions.Core.Contracts.IExecutionWarningSink> _conversionWarnings = new();

    internal void SetConversionWarningSink(ActivityTreeProjection projection, Elsa.Expressions.Core.Contracts.IExecutionWarningSink? warnings)
    {
        if (warnings is not null) _conversionWarnings.AddOrUpdate(projection, warnings);
    }

    private IReadOnlyDictionary<string, TypeReference> _workflowOutputTypes = new Dictionary<string, TypeReference>();

    internal ExecutableNodeCompiler WithOutputDeclarations(IEnumerable<OutputDefinition> outputs)
    {
        _workflowOutputTypes = outputs.ToDictionary(output => output.Name, output => output.Type, StringComparer.Ordinal);
        return this;
    }

    private readonly ValueConversionPlanResolver _conversionPlanResolver = conversionPlanResolver ?? new(wellKnownTypeRegistry: wellKnownTypeRegistry);

    internal RuntimeInputBindingCompiler ConversionCompilerFor(ExecutableNode node, Elsa.Expressions.Core.Contracts.IExecutionWarningSink? warnings, string nodeId)
    {
        var bindingRegistration = InstalledRegistry?.Find(node.ActivityType, node.ActivityTypeVersion);
        var pinnedInputs = node.ActivityContract?.Inputs.Values.Where(input => !input.IsStructureInput).Select(input => input.Key)
            ?? node.InputBindings.Keys;
        RequirePinnedBindingInputs(bindingRegistration, node.ActivityTypeVersion, nodeId, pinnedInputs);
        return inputBindingCompiler.WithConversionBoundary(warnings, nodeId, bindingRegistration);
    }

    public ExecutableNode CompileRoot(
        ActivityNode rootActivity,
        ActivityTreeProjection projection,
        IReadOnlyDictionary<string, ActivityDefinitionVersion> activityRows,
        IReadOnlyDictionary<string, ExecutableNode>? placedActivities = null,
        IEnumerable<VariableDefinition>? workflowVariables = null,
        IEnumerable<InputDefinition>? workflowInputs = null)
    {
        var variables = workflowVariables as IReadOnlyCollection<VariableDefinition> ?? workflowVariables?.ToArray() ?? [];
        if (scriptVariableReadResolver is not null)
            ReadVisibility.AddOrUpdate(projection, new ScopedVariableResolver(activityStructureService)
                .Resolve(variables, rootActivity, ScopedVariablePicker.DefaultMaxDepth, includeIterationScopes: true));
        return CompileNode(
            rootActivity,
            projection,
            activityRows,
            placedActivities ?? new Dictionary<string, ExecutableNode>(),
            variables,
            // A fresh copy per compile: the declared-input index is cached against this exact collection.
            workflowInputs?.ToArray() ?? []);
    }

    /// <summary>
    /// Compiles the unbound root of a source-owned activity template through the same descriptor and
    /// typed-contract path used for ordinary authored workflow nodes. Placement supplies the concrete
    /// boundary bindings later.
    /// </summary>
    public ExecutableNode CompileSourceOwnedRoot(ActivityDefinitionVersion activityVersion)
    {
        ArgumentNullException.ThrowIfNull(activityVersion);

        var descriptor = new RuntimeActivityDescriptor(
            activityVersion.ConsumerKey,
            activityVersion.ConsumerSchemaVersion,
            activityVersion.DescriptorPayload);
        var inputDefinitions = activityVersion.Inputs.ToArray();
        var activityType = activityVersion.Definition?.ActivityTypeKey
            ?? throw new ArgumentException($"Activity version '{activityVersion.Id}' did not include its activity definition.");
        var registered = ReadRegistryDescriptor(activityVersion, descriptor, activityType);
        // A registered activity pins its catalog version. Other source templates retain their consumer contract version.
        var pinnedVersion = registered is null ? activityVersion.ConsumerSchemaVersion : activityVersion.Version;
        var activity = new ActivityNode("root", activityVersion.Id, [], []);
        var activityContract = BuildActivityContract(activity, activityVersion, inputDefinitions,
            registered, structure: null, contractVersion: pinnedVersion);

        return new ExecutableNode(
            executableNodeId: activity.NodeId,
            authoredActivityId: activity.NodeId,
            activityType: activityType,
            activityTypeVersion: pinnedVersion,
            descriptor: descriptor,
            inputBindings: new Dictionary<string, RuntimeInputBinding>(StringComparer.Ordinal),
            outputCaptures: new Dictionary<string, RuntimeOutputCapture>(StringComparer.Ordinal),
            metadata: ScriptResultMetadata.Pin(registered?.ScriptInput,
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), scriptOutcomeAnalyzer, consumed: false, activityId: activity.NodeId),
            activityContract: activityContract);
    }

    private ExecutableNode CompileNode(
        ActivityNode activity,
        ActivityTreeProjection projection,
        IReadOnlyDictionary<string, ActivityDefinitionVersion> activityRows,
        IReadOnlyDictionary<string, ExecutableNode> placedActivities,
        IReadOnlyCollection<VariableDefinition> workflowVariables,
        IReadOnlyCollection<InputDefinition> workflowInputs,
        ActivityChildOutcomeProjection? outcomeProjection = null)
    {
        var placedBoundary = placedActivities.TryGetValue(activity.NodeId, out var placed);
        if (!Enum.IsDefined(activity.ExecutionPlacement) ||
            (activity.ExecutionPlacement == ActivityExecutionPlacement.Background && (activity.Intrinsic is not null || placedBoundary)))
            EnsureBackgroundEligible(new BackgroundEligibilitySubject(activity.NodeId)
            {
                Placement = activity.ExecutionPlacement,
                IsIntrinsic = activity.Intrinsic is not null,
                IsReusableBoundary = placedBoundary
            });

        if (placedBoundary)
        {
            RequireFittingReads(activity.NodeId, placed!.InputBindings, projection, workflowVariables, workflowInputs);
            return placed;
        }

        if (activity.Intrinsic is not null)
            return CompileIntrinsicNode(activity, projection, activityRows, placedActivities, workflowVariables, workflowInputs);

        var activityVersion = activityRows[activity.ActivityVersionId];
        var descriptor = new RuntimeActivityDescriptor(
            activityVersion.ConsumerKey,
            activityVersion.ConsumerSchemaVersion,
            activityVersion.DescriptorPayload);
        var inputDefinitions = activityVersion.Inputs.ToArray();

        var activityType = activityVersion.Definition?.ActivityTypeKey
            ?? throw new ArgumentException($"Activity version '{activity.ActivityVersionId}' did not include its activity definition.");
        var registered = ReadRegistryDescriptor(activityVersion, descriptor, activityType);
        var projectedInputs = ProjectInputs(activity, inputDefinitions, activityStructureService.ProjectInputs(activity));
        projectedInputs.States = LowerWorkflowInputReads(projectedInputs.States, workflowInputs);
        RuntimeInputBindingCompiler.EnsureSecretBindingsAdmissible(activity.NodeId, descriptor, projectedInputs.States);
        // Preserve the pinned catalog carrier. Conversion follows the compatible registration selected at execution.
        var bindingRegistration = InstalledRegistry?.Find(activityType, activityVersion.Version);
        RequirePinnedBindingInputs(bindingRegistration, activityVersion.Version, activity.NodeId,
            inputDefinitions.Where(input => !projectedInputs.StructureKeys.Contains(input.ReferenceKey)).Select(input => input.ReferenceKey));
        var scriptInputKey = registered?.ScriptInput;
        var inputBindings = PinScriptReads(
            activity.NodeId,
            inputBindingCompiler.WithConversionBoundary(
                _conversionWarnings.TryGetValue(projection, out var conversionWarnings) ? conversionWarnings : null, activity.NodeId, bindingRegistration)
                .CompileAll(activity.NodeId, projectedInputs.Definitions, projectedInputs.States),
            projection,
            scriptInputKey,
            out var bodyReadPlan,
            out var bodyWritePlan);
        RequireFittingReads(activity.NodeId, inputBindings, projection, workflowVariables, workflowInputs);
        var childSlots = CompileChildSlots(projection.ChildProjections(activity), projection, activityRows, placedActivities, workflowVariables, workflowInputs);
        EnsureDeclaredStructureHasHandler(activity, activityVersion, activityType);
        var structure = CompileStructure(activity);
        var registeredState = registered?.AccessesWorkflowState == true;
        if (registeredState && (activityVersion.ExecutionType is ActivityExecutionType.Trigger or ActivityExecutionType.Job || structure is not null ||
            childSlots.Count > 0 || activity.ExecutionPlacement == ActivityExecutionPlacement.Background || registered!.Background is not null))
            throw new ArgumentException($"VF-STATE-002: Node '{activity.NodeId}' must be an inline leaf to access workflow state.");
        var activityContract = BuildActivityContract(activity with { Inputs = projectedInputs.States }, activityVersion, projectedInputs.Definitions,
            registered, structure, inputBindings: inputBindings, outcomeProjection: outcomeProjection,
            structureInputKeys: projectedInputs.StructureKeys);

        // A class that declares [Background] runs there in any authored placement.
        if (activity.ExecutionPlacement == ActivityExecutionPlacement.Background || registered?.Background is not null)
            EnsureBackgroundEligible(new BackgroundEligibilitySubject(activity.NodeId)
            {
                HasStructure = structure is not null || registered is { Kind: Contracts.ActivityKind.Composite },
                HasChildren = childSlots.Count > 0,
                Contract = activityContract,
                InputBindings = inputBindings
            });

        EnsureConnectedOutcomesDeclared(activity, childSlots);

        if (activityContract?.AccessesWorkflowState == true && structure is not null && (bodyWritePlan?.WorkflowState.AccessesState ?? true))
            throw new ArgumentException($"VF-STATE-002: Structural node '{activity.NodeId}' cannot access workflow state from its body.");

        var outputCaptures = CompileOutputCaptures(activity, activityContract, workflowVariables);

        return new ExecutableNode(
            executableNodeId: activity.NodeId,
            authoredActivityId: activity.NodeId,
            activityType: activityType,
            activityTypeVersion: activityVersion.Version,
            descriptor: descriptor,
            inputBindings: inputBindings,
            outputCaptures: outputCaptures,
            metadata: ScriptResultMetadata.Pin(scriptInputKey, inputBindings, WithBodyReadPlan(
                StepVariableWriteMetadata.Pin(
                    CompileNodeMetadata(activity.NodeId, activityVersion.ExecutionType.ToString(), activity.LostUpdateMode, activity.DisableBackgroundInputRefresh),
                    projectedInputs.Definitions,
                    inputBindings,
                    activityContract,
                    workflowVariables,
                    bodyWritePlan,
                    registeredState),
                bodyReadPlan), scriptOutcomeAnalyzer, outputCaptures.ContainsKey("result"), activity.NodeId),
            childSlots: childSlots,
            structure: structure,
            activityContract: activityContract,
            executionPlacement: activity.ExecutionPlacement);
    }

    private static void RequirePinnedBindingInputs(Contracts.ActivityRegistration? registration, string version, string node,
        IEnumerable<string> pinnedInputs)
    {
        if (registration is null ||
            !Elsa.Primitives.Versioning.SemVer.TryParse(version, out var pinned) ||
            !Elsa.Primitives.Versioning.SemVer.TryParse(registration.Descriptor.Version, out var installed) || installed <= pinned)
            return;
        var available = registration.Descriptor.Inputs.Select(input => input.Key).ToHashSet(StringComparer.Ordinal);
        if (pinnedInputs.FirstOrDefault(input => !available.Contains(input)) is { } missing)
            throw new ArgumentException($"Node '{node}': {registration.Descriptor.Type} {registration.Descriptor.Version} does not preserve pinned input '{missing}'.");
    }

    /// <summary>
    /// Pins the script reads of the inputs a workflow authors on a placed reusable activity (spec 1222): they are compiled
    /// before the node tree, so they get their pins here, against the scopes visible to the placed node.
    /// </summary>
    public IReadOnlyDictionary<string, RuntimeInputBinding> PinPlacedBoundaryReads(
        ActivityNode rootActivity,
        ActivityTreeProjection projection,
        IEnumerable<VariableDefinition> workflowVariables,
        string nodeId,
        IReadOnlyDictionary<string, RuntimeInputBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(projection);
        if (scriptVariableReadResolver is null)
            return bindings;
        if (!ReadVisibility.TryGetValue(projection, out _))
            ReadVisibility.AddOrUpdate(projection, new ScopedVariableResolver(activityStructureService)
                .Resolve(workflowVariables, rootActivity, ScopedVariablePicker.DefaultMaxDepth, includeIterationScopes: true));
        return PinScriptReads(nodeId, bindings, projection, scriptBodyInputKey: null, out _, out _);
    }

    private static Dictionary<string, string> WithBodyReadPlan(Dictionary<string, string> metadata, ScriptBodyReadPlan? plan)
    {
        if (plan is not null)
            metadata[RuntimeMetadataKeys.ScriptBodyReadPlan] = plan.Serialize();
        return metadata;
    }

    /// <summary>
    /// Pins the variable reads of every script input of a node (spec 1222 FR-001 to FR-004, FR-008, FR-009, FR-012,
    /// FR-014, FR-017, FR-023). Each input expression in a language that reads variables by name is parsed; each name it
    /// reads literally becomes a <c>Variable</c> parameter keyed <c>variables.&lt;name&gt;</c> that records the nearest
    /// declaring scope, and a computed or opaque read adds the fallback marker with the conservative read report. The
    /// authored source is never rewritten. Pins are derived, so any authored <c>variables.</c> parameter is replaced by
    /// what publish resolves; explicit <c>args</c> parameters stay. A name that resolves to no visible declaration, or to
    /// a transient variable, refuses publication. The script input of a script activity becomes its body read plan,
    /// kept apart from the input snapshot (FR-004, FR-033).
    /// </summary>
    private IReadOnlyDictionary<string, RuntimeInputBinding> PinScriptReads(
        string nodeId,
        IReadOnlyDictionary<string, RuntimeInputBinding> bindings,
        ActivityTreeProjection projection,
        string? scriptBodyInputKey,
        out ScriptBodyReadPlan? bodyReadPlan,
        out ScriptVariableReadPlan? bodyWritePlan)
    {
        bodyReadPlan = null;
        bodyWritePlan = null;
        if (scriptVariableReadResolver is null || !ReadVisibility.TryGetValue(projection, out var visibility))
            return bindings;

        var scopes = visibility.GetVisibleScopes(nodeId);
        var pinned = new Dictionary<string, RuntimeInputBinding>(StringComparer.Ordinal);
        foreach (var (key, binding) in bindings)
        {
            if (scriptBodyInputKey is not null &&
                StringComparer.Ordinal.Equals(key, scriptBodyInputKey) &&
                binding.Source == RuntimeInputBindingSource.Literal &&
                binding.Literal?.InlineValue is { ValueKind: JsonValueKind.String } script &&
                scriptVariableReadResolver.Resolve("JavaScript", script.GetString()!, scopes, scriptBody: true) is { } bodyPlan)
            {
                EnsureBodyWritesAllowed(nodeId, key, script.GetString()!, bodyPlan);
                EnsureResolvable(nodeId, key, bodyPlan);
                bodyWritePlan = bodyPlan;
                if (bodyPlan.Pinned.Count > 0 || bodyPlan.NeedsFallback)
                    bodyReadPlan = new ScriptBodyReadPlan(key, "JavaScript", bodyPlan.PinnedParameters(), bodyPlan.Fallback());
                pinned[key] = binding;
                continue;
            }

            if (binding.Expression is not { } expression ||
                !scriptVariableReadResolver.Supports(expression.Language) ||
                scriptVariableReadResolver.Resolve(expression.Language, expression.Expression, scopes) is not { } plan)
            {
                pinned[key] = binding;
                continue;
            }

            EnsureReadOnly(nodeId, key, plan);
            EnsureResolvable(nodeId, key, plan);
            var parameters = expression.Parameters
                .Where(parameter => !ExpressionParameterSurfaces.TryGetVariableName(parameter.Key, out _))
                .ToDictionary(parameter => parameter.Key, parameter => parameter.Value, StringComparer.Ordinal);
            foreach (var (name, parameter) in plan.PinnedParameters())
                parameters[name] = parameter;
            pinned[key] = new RuntimeInputBinding(
                binding.InputName,
                binding.TargetType,
                binding.EffectivePolicy,
                binding.Source,
                binding.Selection,
                binding.Literal,
                binding.WorkflowRequest,
                binding.Variable,
                binding.ActivityResult,
                new RuntimeExpressionBinding(
                    expression.Language,
                    expression.Expression,
                    expression.ResultType,
                    expression.Metadata,
                    parameters,
                    expression.Options,
                    expression.CapabilityProfile,
                    expression.ParameterConversionPlans
                        .Where(conversion => parameters.ContainsKey(conversion.Key))
                        .ToDictionary(conversion => conversion.Key, conversion => conversion.Value, StringComparer.Ordinal),
                    plan.Fallback()),
                binding.Metadata,
                binding.ConversionPlan,
                binding.ConversionRequest,
                binding.Secret);
        }

        return pinned;
    }

    /// <summary>
    /// Spec 1228 FR-006a, ADR 0083 <c>binding-readonly-v1</c>: an input expression only reads. One that the source shows
    /// assigning a variable, or a member of one, is refused here; a write publication cannot see fails at run time.
    /// </summary>
    private static void EnsureReadOnly(string nodeId, string inputKey, ScriptVariableReadPlan plan)
    {
        if (plan.WorkflowState.ReferencesCapability)
            throw new ArgumentException($"VF-STATE-002: Input '{inputKey}' on node '{nodeId}' cannot access body workflow state. Use an inline leaf body.");
        if (plan.Writes.Count == 0)
            return;
        var write = plan.Writes[0];
        throw new ArgumentException(
            $"Input '{inputKey}' on activity node '{nodeId}': " +
            ScriptVariableReadDiagnostics.DescribeInputExpressionWrite(write.Name, write.Path));
    }

    /// <summary>
    /// Spec 1231 FR-020: a script body's literal writes name declared, durable, writable variables. Each refusal names the
    /// position in the script and the target; a computed or opaque write publishes and is checked when it runs (FR-020a).
    /// </summary>
    private static void EnsureBodyWritesAllowed(string nodeId, string inputKey, string script, ScriptVariableReadPlan plan)
    {
        if (plan.WorkflowState.HasInvalidLiteralCall)
            throw new ArgumentException("VF-STATE-001: A workflow-state call has an invalid literal output name, identity kind, argument count or undefined payload. Use a nonblank string output name, string/null identity, defined JSON payload and exact method arguments.");
        foreach (var (write, code) in plan.RefusedLiteralWrites(IsTransient))
            throw new ArgumentException(ScriptVariableReadDiagnostics.DescribeLiteralWriteRefusal(code, inputKey, nodeId, script, write));
    }

    private static bool IsTransient(VariableDefinition variable)
    {
        var storageProfile = StringComparer.Ordinal.Equals(variable.StorageDriverType, WellKnownRuntimeDurableValueStorageDrivers.Json)
            ? null
            : variable.StorageDriverType;
        return ValuePolicyCombiner.ToProtectionPolicy(ValuePolicyCombiner.FromAuthoredStorage(storageProfile)).Lifecycle == DurableValueLifecycle.None;
    }

    private static void EnsureResolvable(string nodeId, string inputKey, ScriptVariableReadPlan plan)
    {
        if (plan.Unresolved.Count > 0)
        {
            var name = plan.Unresolved[0];
            throw new ArgumentException(
                $"{ScriptVariableReadDiagnostics.UnresolvedLiteralRead}: Input '{inputKey}' on activity node '{nodeId}' reads variable '{name}' by name, " +
                "but no variable with that name is visible from the node. Declare it on the workflow or an enclosing container, " +
                "or correct the name. A loop index is visible only inside the loop's body, and ForEach declares currentIndex only " +
                "while ExposeIndex is not the literal false.");
        }

        foreach (var read in plan.Pinned.Where(read => !read.IsIterationValue))
        {
            if (IsTransient(read.Variable))
                throw new ArgumentException(
                    $"{ScriptVariableReadDiagnostics.TransientLiteralRead}: Input '{inputKey}' on activity node '{nodeId}' reads transient variable '{read.Name}' by name; " +
                    "its value cannot enter the step's input snapshot. Make the variable durable or stop reading it here.");
        }
    }

    private static Dictionary<string, string> CompileNodeMetadata(string nodeId, string executionType, LostUpdateMode nodeLostUpdateMode, bool disableBackgroundInputRefresh = false)
    {
        var metadata = new Dictionary<string, string>
        {
            ["authoredNodeId"] = nodeId,
            [TriggerNodeMetadata.ExecutionTypeKey] = executionType
        };

        // Spec 1221 FR-012: strict read-modify-write is the node's opt-in, set through the design API. The default mode is
        // pinned by the key's absence.
        if (nodeLostUpdateMode == LostUpdateMode.Fault)
            metadata[RuntimeMetadataKeys.LostUpdateMode] = RuntimeMetadataKeys.LostUpdateModeFault;
        // Spec 1221 FR-019: the node's opt-out of the background admission refresh; refresh on is pinned by absence.
        if (disableBackgroundInputRefresh)
            metadata[RuntimeMetadataKeys.BackgroundInputRefresh] = RuntimeMetadataKeys.BackgroundInputRefreshOff;

        return metadata;
    }

    private static (InputDefinition[] Definitions, ArgumentState[] States, HashSet<string> StructureKeys) ProjectInputs(
        ActivityNode activity,
        InputDefinition[] catalogInputs,
        ActivityStructureInputProjection projection)
    {
        var catalogByKey = catalogInputs.ToDictionary(input => input.ReferenceKey, StringComparer.Ordinal);
        var consumed = projection.ConsumedInputKeys.ToHashSet(StringComparer.Ordinal);
        if (consumed.Any(key => !catalogByKey.ContainsKey(key)))
            throw new ArgumentException($"Structure on node '{activity.NodeId}' consumes an undeclared activity input.");
        var definitions = catalogInputs.Where(input => !consumed.Contains(input.ReferenceKey)).ToList();
        var states = activity.Inputs.Where(input => !consumed.Contains(input.ReferenceKey)).ToList();
        var structureKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in projection.Inputs)
        {
            if (!structureKeys.Add(input.ReferenceKey))
                throw new ArgumentException($"Structure on node '{activity.NodeId}' declares duplicate input '{input.ReferenceKey}'.");
            var definition = input.Definition ?? catalogByKey.GetValueOrDefault(input.ReferenceKey)
                ?? throw new ArgumentException($"Structure input '{input.ReferenceKey}' on node '{activity.NodeId}' has no declaration.");
            if (!StringComparer.Ordinal.Equals(definition.ReferenceKey, input.ReferenceKey))
                throw new ArgumentException($"Structure input '{input.ReferenceKey}' on node '{activity.NodeId}' does not match its declaration.");
            definitions.Add(definition);
            if (input.State is { } state) states.Add(state with { ReferenceKey = input.ReferenceKey });
        }
        return (definitions.ToArray(), states.ToArray(), structureKeys);
    }

    // ADR 0093 decision 3: the eligibility component decides; publication only refuses what it reports.
    private static void EnsureBackgroundEligible(BackgroundEligibilitySubject subject)
    {
        if (BackgroundEligibility.Check(subject) is { } refusal)
            throw new InvalidOperationException(refusal.Message);
    }

    /// <summary>
    /// Turns a leaf activity's authored outputs (<see cref="ActivityNode.Outputs"/>) into durable output captures
    /// against its typed result-projection contracts. An activity with no authored outputs yields none, preserving
    /// the prior empty-capture behavior; the shared <see cref="RuntimeOutputCaptureCompiler"/> enforces the same
    /// workflow-scope Variable rules as the reusable-activity boundary path.
    /// </summary>
    private IReadOnlyDictionary<string, RuntimeOutputCapture> CompileOutputCaptures(
        ActivityNode activity,
        Elsa.Workflows.Runtime.Core.Models.ActivityContract? activityContract,
        IReadOnlyCollection<VariableDefinition> workflowVariables)
    {
        var authoredOutputs = activity.Outputs as IReadOnlyCollection<ArgumentState> ?? activity.Outputs.ToArray();
        var projections = activityContract?.Result.Projections.Values.ToArray() ?? [];
        if (authoredOutputs.Count == 0)
            return new Dictionary<string, RuntimeOutputCapture>(StringComparer.Ordinal);

        return outputCaptureCompiler.CompileResultProjectionOutputs(
            activity.NodeId,
            projections,
            authoredOutputs,
            workflowVariables);
    }

    // A workflow's request is keyed by each declared input's name, so an authored Input read of a declared input's
    // reference key is the request read of that input's name. Anything else is left for the analysis to refuse.
    // The index is the data selection analysis's own, cached against the exact input collection a compile passes in.
    internal static ArgumentState[] LowerWorkflowInputReads(ArgumentState[] states, IReadOnlyCollection<InputDefinition> workflowInputs)
    {
        if (workflowInputs.Count == 0)
            return states;
        var index = DeclaredInputIndexes.GetValue(workflowInputs, inputs => new DeclaredInputIndex(inputs));
        return states.Select(state => InputReadLowering.Lower(state, referenceKey =>
            index.TryFind(referenceKey, out var input) ? input.Name : null)).ToArray();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyCollection<InputDefinition>, DeclaredInputIndex> DeclaredInputIndexes = new();

    private ExecutableNode CompileIntrinsicNode(
        ActivityNode activity,
        ActivityTreeProjection projection,
        IReadOnlyDictionary<string, ActivityDefinitionVersion> activityRows,
        IReadOnlyDictionary<string, ExecutableNode> placedActivities,
        IReadOnlyCollection<VariableDefinition> workflowVariables,
        IReadOnlyCollection<InputDefinition> workflowInputs)
    {
        var intrinsic = activity.Intrinsic!;
        var runtimeKind = intrinsic.Kind switch
        {
            AuthoredWorkflowIntrinsicKind.Set => WorkflowIntrinsicKind.Set,
            AuthoredWorkflowIntrinsicKind.Merge => WorkflowIntrinsicKind.Merge,
            AuthoredWorkflowIntrinsicKind.Reduce => WorkflowIntrinsicKind.Reduce,
            AuthoredWorkflowIntrinsicKind.Return => WorkflowIntrinsicKind.Return,
            AuthoredWorkflowIntrinsicKind.Control => WorkflowIntrinsicKind.Control,
            AuthoredWorkflowIntrinsicKind.SetCorrelationId => WorkflowIntrinsicKind.SetCorrelationId,
            AuthoredWorkflowIntrinsicKind.SetInstanceName => WorkflowIntrinsicKind.SetInstanceName,
            AuthoredWorkflowIntrinsicKind.SetOutput => WorkflowIntrinsicKind.SetOutput,
            AuthoredWorkflowIntrinsicKind.Finish => WorkflowIntrinsicKind.Finish,
            _ => throw new ArgumentOutOfRangeException(nameof(intrinsic.Kind), intrinsic.Kind, "Authored workflow intrinsic kind is not defined.")
        };
        var stringType = new TypeReference("String");
        // Studio authors the intrinsic with a dynamic value type. The selected declaration owns the
        // assignment contract, including collection shape; never publish a stale authoring fallback as
        // the destination type and defer the mismatch to scheduler dispatch.
        var valueType = intrinsic.Variable is { } target
            ? ResolveIntrinsicVariableType(activity.NodeId, target, projection, workflowVariables)
            : intrinsic.ValueType;
        if (runtimeKind == WorkflowIntrinsicKind.SetOutput &&
            activity.Inputs.FirstOrDefault(input => input.ReferenceKey == WorkflowIntrinsicInputKeys.Name)?.Value is { } nameArgument &&
            StringComparer.OrdinalIgnoreCase.Equals(nameArgument.ExpressionType, "Literal"))
        {
            var outputName = nameArgument.Value switch
            {
                JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
                _ => null
            };
            if (outputName is not null && _workflowOutputTypes.TryGetValue(outputName, out var declaredType))
                valueType = declaredType;
        }
        // Spec 1248: a Finish outcome may be an expression, read as the type it declares. One that declares Any lets the
        // executor see a list or a non-string as it is and refuse it with the node's own message.
        var computedFinish = runtimeKind == WorkflowIntrinsicKind.Finish && IsComputedOutcome(activity);
        var inputTypes = runtimeKind switch
        {
            WorkflowIntrinsicKind.Finish when computedFinish =>
                new Dictionary<string, TypeReference>(StringComparer.Ordinal) { [WorkflowIntrinsicInputKeys.Outcome] = ComputedOutcomeType(activity) ?? stringType },
            WorkflowIntrinsicKind.Control or WorkflowIntrinsicKind.Finish =>
                new Dictionary<string, TypeReference>(StringComparer.Ordinal) { [WorkflowIntrinsicInputKeys.Outcome] = stringType },
            WorkflowIntrinsicKind.SetOutput =>
                new Dictionary<string, TypeReference>(StringComparer.Ordinal)
                {
                    [WorkflowIntrinsicInputKeys.Name] = stringType,
                    [WorkflowIntrinsicInputKeys.Value] = valueType!
                },
            _ => new Dictionary<string, TypeReference>(StringComparer.Ordinal) { [WorkflowIntrinsicInputKeys.Value] = valueType! }
        };
        var authoredInputs = LowerWorkflowInputReads(activity.Inputs.ToArray(), workflowInputs)
            .ToDictionary(input => input.ReferenceKey, StringComparer.Ordinal);
        if (authoredInputs.Count != inputTypes.Count || inputTypes.Keys.Any(key => !authoredInputs.ContainsKey(key)))
        {
            throw new ArgumentException(
                $"Workflow intrinsic node '{activity.NodeId}' requires exactly these inputs: {string.Join(", ", inputTypes.Keys.Order(StringComparer.Ordinal))}.");
        }

        // An intrinsic writes its value straight into a durable variable or workflow output, so a secret resolved
        // there would be persisted.
        var secretInputKey = RuntimeInputBindingCompiler.SecretInputKeys(activity.Inputs).FirstOrDefault();
        if (secretInputKey is not null)
            throw SecretBindingDiagnostics.IntrinsicInputRefused(activity.NodeId, secretInputKey);

        var bindings = inputTypes.ToDictionary(
            input => input.Key,
            input => inputBindingCompiler.CompileIntrinsicInput(
                activity.NodeId,
                new InputDefinition(
                    input.Key,
                    input.Key,
                    input.Value,
                    StorageDriverType: null,
                    DisplayName: input.Key,
                    Category: null,
                    IsNullable: input.Key == WorkflowIntrinsicInputKeys.Value ||
                                computedFinish && input.Key == WorkflowIntrinsicInputKeys.Outcome,
                    IsRequired: true),
                authoredInputs[input.Key]),
            StringComparer.Ordinal);
        bindings = new Dictionary<string, RuntimeInputBinding>(
            PinScriptReads(activity.NodeId, bindings, projection, scriptBodyInputKey: null, out _, out _),
            StringComparer.Ordinal);
        RequireFittingReads(activity.NodeId, bindings, projection, workflowVariables, workflowInputs);
        if (intrinsic.Variable is not null)
        {
            var key = WorkflowIntrinsicInputKeys.Value;
            bindings[key] = PinIntrinsicSourceConversion(activity.NodeId, bindings[key], projection, workflowVariables, workflowInputs);
        }
        foreach (var literalKey in LiteralIntrinsicKeys(runtimeKind).Where(key => !computedFinish || key != WorkflowIntrinsicInputKeys.Outcome))
        {
            var binding = bindings[literalKey];
            if (binding.Source != RuntimeInputBindingSource.Literal ||
                binding.Literal is not { Presence: ValuePresence.Present, InlineValue.ValueKind: JsonValueKind.String } literal ||
                string.IsNullOrWhiteSpace(literal.InlineValue.Value.GetString()))
            {
                throw new ArgumentException($"Workflow {runtimeKind} intrinsic node '{activity.NodeId}' requires a non-blank literal '{literalKey}'.");
            }
        }
        var variable = intrinsic.Variable is null
            ? null
            : new RuntimeVariableReference(
                intrinsic.Variable.ReferenceKey,
                intrinsic.Variable.IsWorkflowScope ? VariableReference.WorkflowScopeId : intrinsic.Variable.DeclaringScopeId!);
        var activityType = $"elsa.intrinsic.{intrinsic.Kind.ToString().ToLowerInvariant()}";
        var descriptorPayload = JsonSerializer.SerializeToElement(new
        {
            kind = intrinsic.Kind.ToString(),
            schemaVersion = "1.0.0"
        });

        return new ExecutableNode(
            executableNodeId: activity.NodeId,
            authoredActivityId: activity.NodeId,
            activityType: activityType,
            activityTypeVersion: "1.0.0",
            descriptorType: WellKnownRuntimeActivityConsumers.Intrinsic,
            descriptorPayload: descriptorPayload,
            inputBindings: bindings,
            metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["authoredNodeId"] = activity.NodeId,
                [TriggerNodeMetadata.ExecutionTypeKey] = ActivityExecutionType.Action.ToString()
            },
            childSlots: CompileChildSlots(projection.ChildProjections(activity), projection, activityRows, placedActivities, workflowVariables, workflowInputs),
            structure: CompileStructure(activity),
            activityContract: null,
            intrinsicKind: runtimeKind,
            intrinsicVariable: variable);
    }

    /// <summary>
    /// Refuses a whole-variable or workflow-input read whose declared type can never have the JSON shape its input needs
    /// (spec 1228 FR-021a). These bindings pin no conversion plan, so no plan refuses them.
    /// </summary>
    private void RequireFittingReads(
        string nodeId,
        IReadOnlyDictionary<string, RuntimeInputBinding> bindings,
        ActivityTreeProjection projection,
        IReadOnlyCollection<VariableDefinition> workflowVariables,
        IReadOnlyCollection<InputDefinition> workflowInputs)
    {
        foreach (var binding in bindings.Values)
        {
            if (DeclaredReadType(binding, projection, workflowVariables, workflowInputs) is not { } declared)
                continue;
            var source = ValueTypeDescriptor.FromTypeReference(declared);
            _conversionPlanResolver.RequireFittingShape(source, ValueRepresentationDefaults.Infer(source), binding.TargetType,
                new ValueConversionBindingContext(nodeId, binding.InputKey, ValueConversionBindingKind.Input));
        }
    }

    private RuntimeInputBinding PinIntrinsicSourceConversion(
        string nodeId,
        RuntimeInputBinding binding,
        ActivityTreeProjection projection,
        IReadOnlyCollection<VariableDefinition> workflowVariables,
        IReadOnlyCollection<InputDefinition> workflowInputs)
    {
        var sourceType = DeclaredReadType(binding, projection, workflowVariables, workflowInputs);
        if (sourceType is null && binding.Source == RuntimeInputBindingSource.VariableRead)
            throw UndeclaredIntrinsicVariable(nodeId, ToVariableReference(binding));
        return inputBindingCompiler.PinAssignmentSourceConversion(nodeId, binding, sourceType, _conversionPlanResolver);
    }

    /// <summary>The declared type of the whole variable or workflow input a binding reads; null for any other binding.</summary>
    private TypeReference? DeclaredReadType(
        RuntimeInputBinding binding,
        ActivityTreeProjection projection,
        IReadOnlyCollection<VariableDefinition> workflowVariables,
        IReadOnlyCollection<InputDefinition> workflowInputs) => binding.Source switch
    {
        RuntimeInputBindingSource.VariableRead => FindVariableType(ToVariableReference(binding), projection, workflowVariables),
        RuntimeInputBindingSource.WorkflowRequest when string.IsNullOrWhiteSpace(binding.WorkflowRequest!.Path) =>
            workflowInputs.SingleOrDefault(input => StringComparer.Ordinal.Equals(input.Name, binding.WorkflowRequest.MemberKey))?.Type,
        _ => null
    };

    private static VariableReference ToVariableReference(RuntimeInputBinding binding) =>
        new(binding.Variable!.VariableKey, binding.Variable.DeclaringScopeId);

    private TypeReference ResolveIntrinsicVariableType(
        string nodeId,
        VariableReference target,
        ActivityTreeProjection projection,
        IReadOnlyCollection<VariableDefinition> workflowVariables) =>
        FindVariableType(target, projection, workflowVariables) ?? throw UndeclaredIntrinsicVariable(nodeId, target);

    private static ArgumentException UndeclaredIntrinsicVariable(string nodeId, VariableReference target) =>
        new($"Workflow intrinsic node '{nodeId}' targets undeclared variable '{target.ReferenceKey}' in scope '{target.DeclaringScopeId}'.");

    private TypeReference? FindVariableType(
        VariableReference target,
        ActivityTreeProjection projection,
        IReadOnlyCollection<VariableDefinition> workflowVariables)
    {
        // Visibility is checked by ValidateIntrinsicVariableTargets before node compilation. Resolve
        // this exact declaring scope, rather than a display name that may be shadowed in another scope.
        IEnumerable<VariableDefinition> declarations = workflowVariables;
        if (!target.IsWorkflowScope)
        {
            var owner = projection.Nodes.FirstOrDefault(node => StringComparer.Ordinal.Equals(node.NodeId, target.DeclaringScopeId));
            declarations = owner is null ? [] : [.. activityStructureService.ProjectScopedVariables(owner), .. activityStructureService.ProjectIterationVariables(owner)];
        }

        return declarations.SingleOrDefault(variable => StringComparer.Ordinal.Equals(variable.ReferenceKey, target.ReferenceKey))?.Type;
    }

    /// <summary>
    /// Whether a Finish node's outcome is bound to an expression rather than a literal (spec 1248). A literal stays the
    /// published, checked form; an expression is evaluated when the node runs.
    /// </summary>
    private static bool IsComputedOutcome(ActivityNode activity) =>
        activity.Inputs.FirstOrDefault(input => input.ReferenceKey == WorkflowIntrinsicInputKeys.Outcome)?.Value is { ExpressionType: { Length: > 0 } type } &&
        !StringComparer.OrdinalIgnoreCase.Equals(type, "Literal") &&
        !StringComparer.OrdinalIgnoreCase.Equals(type, "Object") &&
        !StringComparer.OrdinalIgnoreCase.Equals(type, "Default");

    private static TypeReference? ComputedOutcomeType(ActivityNode activity) =>
        RuntimeInputBindingCompiler.TryReadPortableExpressionDefinition(
            activity.Inputs.First(input => input.ReferenceKey == WorkflowIntrinsicInputKeys.Outcome).Value.Value, out var definition)
            ? definition.ResultType
            : null;

    private static IReadOnlyCollection<string> LiteralIntrinsicKeys(WorkflowIntrinsicKind kind) => kind switch
    {
        WorkflowIntrinsicKind.Control or WorkflowIntrinsicKind.Finish => [WorkflowIntrinsicInputKeys.Outcome],
        WorkflowIntrinsicKind.SetOutput => [WorkflowIntrinsicInputKeys.Name],
        _ => []
    };

    private static Contracts.ActivityDescriptor? ReadRegistryDescriptor(ActivityDefinitionVersion version, RuntimeActivityDescriptor descriptor, string typeKey)
    {
        var registered = RegistryActivityDescriptorReader.Read(descriptor);
        return registered is null || registered.Type == typeKey && registered.Version == version.Version
            ? registered
            : throw new ArgumentException($"Activity version '{version.Id}' has a registered descriptor for {registered.Type} {registered.Version}.");
    }

    private static TypeReference RegistryType(string alias, string? shape, TypeReference? element)
    {
        if (string.IsNullOrWhiteSpace(alias))
            throw new ArgumentException("A registered result requires a type alias.");
        if (shape is null)
            return new(alias);
        if (!Enum.TryParse<CollectionKind>(shape, ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
            throw new ArgumentException($"Registered result collection shape '{shape}' is invalid.");
        return new(alias, kind, element);
    }

    private static Elsa.Workflows.Runtime.Core.Models.ActivityContract? BuildActivityContract(
        ActivityNode activity,
        ActivityDefinitionVersion activityVersion,
        IReadOnlyCollection<InputDefinition> inputDefinitions,
        Contracts.ActivityDescriptor? registered,
        ExecutableActivityStructure? structure,
        IReadOnlyDictionary<string, RuntimeInputBinding>? inputBindings = null,
        ActivityChildOutcomeProjection? outcomeProjection = null,
        IReadOnlySet<string>? structureInputKeys = null,
        string? contractVersion = null)
    {
        if (registered is null)
            return null;

        // Without a typed result, an activity completes with an outcome only.
        var resultReference = registered.Result is { } result
            ? RegistryType(result.Type, result.CollectionKind, result.Element)
            : TypeReferenceFactory.FromClrType(typeof(Contracts.ActivityUnit), TypeAliasConvention.CanonicalAlias);
        var inputStates = activity.Inputs.ToDictionary(input => input.ReferenceKey, StringComparer.Ordinal);
        var inputs = inputDefinitions.Select(input =>
        {
            inputStates.TryGetValue(input.ReferenceKey, out var state);
            // Spec 1231 FR-022: a variable-reference input pins the variable it names, never a value; its value type and
            // direction are its reference facts.
            if (RuntimeInputBindingCompiler.IsVariableReferenceInput(input))
            {
                return new Elsa.Workflows.Runtime.Core.Models.ActivityInputContract(
                    input.ReferenceKey,
                    input.Name,
                    new ValueTypeDescriptor(ActivityInputVariableReference.TypeAlias),
                    isRequired: true,
                    isNullable: false,
                    hasDefault: false,
                    defaultValue: null,
                    ActivityValuePolicy.Default)
                {
                    VariableReference = new ActivityInputVariableReference(
                        StringComparer.Ordinal.Equals(input.VariableAccess, InputVariableAccess.ReadWrite) ? ActivityVariableAccess.ReadWrite : ActivityVariableAccess.Read,
                        ValueTypeDescriptor.FromTypeReference(input.Type))
                };
            }

            return new Elsa.Workflows.Runtime.Core.Models.ActivityInputContract(
                input.ReferenceKey,
                input.Name,
                ValueTypeDescriptor.FromTypeReference(input.Type),
                input.IsRequired,
                input.IsNullable,
                input.DefaultValue.HasValue,
                input.DefaultValue,
                RuntimeInputBindingCompiler.EffectivePolicy(activity.NodeId, input, state),
                isCredential: input.IsCredential == true,
                connectionType: input.ConnectionType)
            { IsStructureInput = structureInputKeys?.Contains(input.ReferenceKey) == true };
        });
        var outputDefinitions = activityVersion.Outputs.ToDictionary(output => output.ReferenceKey, StringComparer.Ordinal);
        var outputStates = activity.Outputs.ToDictionary(output => output.ReferenceKey, StringComparer.Ordinal);
        ActivityResultProjectionContract Projection(string key, string path, TypeReference reference, bool isRequired,
            ValueRepresentation? representation)
        {
            outputDefinitions.TryGetValue(key, out var outputDefinition);
            outputStates.TryGetValue(key, out var outputState);
            var type = ValueTypeDescriptor.FromTypeReference(reference);
            return new(key, path, type, isRequired,
                CompileActivityPolicy(outputDefinition?.StorageDriverType, outputState, $"Result projection '{key}' on activity node '{activity.NodeId}'"),
                outputDefinition?.SourceRepresentation ?? representation ?? ValueRepresentationDefaults.Infer(type));
        }

        var projections = registered.Outputs.Select(output => Projection(output.Key, output.Path ?? "$",
            RegistryType(output.Type, output.CollectionKind, output.Element), output.IsRequired, output.SourceRepresentation)).ToArray();
        var outcomes = ResolveOutcomes(registered, structure, inputBindings).ToHashSet(StringComparer.Ordinal);
        if (outcomeProjection is not null && StringComparer.Ordinal.Equals(outcomeProjection.ActivityTypeKey, registered.Type))
        {
            outcomes.UnionWith(outcomeProjection.OutcomeNames);
            // A structure can also declare a fixed literal outcome that intentionally selects its default path.
            if (outcomeProjection.LiteralOutcomeInputKey is { } inputKey &&
                inputBindings?.GetValueOrDefault(inputKey)?.LiteralValue is { ValueKind: JsonValueKind.String } literal &&
                !string.IsNullOrWhiteSpace(literal.GetString()))
                outcomes.Add(literal.GetString()!.Trim());
        }
        var resultPolicy = projections.Aggregate(
            ActivityValuePolicy.Default with { Lifecycle = ActivityValueLifecycle.Result },
            (policy, projection) => ValuePolicyCombiner.Combine(
                policy,
                projection.Policy,
                $"Atomic result on activity node '{activity.NodeId}'"));

        return new Elsa.Workflows.Runtime.Core.Models.ActivityContract(
            registered.Type,
            contractVersion ?? activityVersion.Version,
            Contracts.ActivityRegistry.CatalogConsumer,
            activityVersion.DescriptorPayload,
            inputs,
            new ActivityResultContract(
                ValueTypeDescriptor.FromTypeReference(resultReference),
                isRequired: registered.Result is not null,
                resultPolicy,
                projections,
                ValueRepresentationDefaults.Infer(ValueTypeDescriptor.FromTypeReference(resultReference))),
            outcomes,
            new ActivityActivationRequirement(Contracts.ActivityRegistry.CatalogConsumer, registered.Type),
            registered.SideEffects,
            supportsBackgroundExecution: registered.Background is not null,
            accessesUndeclaredVariables: registered.ScriptInput is not null,
            accessesWorkflowState: registered.AccessesWorkflowState || registered.ScriptInput is not null);
    }

    /// <summary>
    /// <c>VF-AUTH-011</c> (spec 1208 FR-019): every connection a structure owns must leave its source child on a port in
    /// that child's pinned outcome set. A connection on an undeclared port would publish and never be followed.
    /// Children without a pinned contract (intrinsics, structural activities without a result) are not checked here.
    /// </summary>
    private void EnsureConnectedOutcomesDeclared(ActivityNode activity, IEnumerable<ExecutableChildSlot> childSlots)
    {
        var usages = activityStructureService.ProjectChildContractMemberUsage(activity);
        if (usages.Count == 0)
            return;

        var children = new Dictionary<string, ExecutableNode>(StringComparer.Ordinal);
        foreach (var child in childSlots.SelectMany(slot => slot.Activities))
            children.TryAdd(child.ExecutableNodeId, child);

        foreach (var usage in usages)
        {
            if (!children.TryGetValue(usage.NodeId, out var child) || child.ActivityContract is not { } contract)
                continue;

            foreach (var port in usage.MemberUsage.Where(member => member.MemberKind == "Outcome").Select(member => member.ReferenceKey))
            {
                if (!contract.Outcomes.Contains(port, StringComparer.Ordinal))
                    throw new ArgumentException(
                        $"VF-AUTH-011: A connection in activity node '{activity.NodeId}' leaves '{usage.NodeId}' on port '{port}', which is not in its " +
                        $"outcome set [{string.Join(", ", contract.Outcomes.Select(name => $"'{name}'"))}]. Connect it from a declared outcome, or remove it.");
            }
        }
    }

    private static ActivityValuePolicy CompileActivityPolicy(
        string? ownerStorageProfile,
        ArgumentState? authored,
        string valueRole)
    {
        var owner = ValuePolicyCombiner.FromAuthoredStorage(ownerStorageProfile);
        if (authored is null)
            return owner;

        var authoredMinimum = ValuePolicyCombiner.FromAuthoredStorage(authored.StorageDriverType, authored.IsSensitive == true);
        return ValuePolicyCombiner.Combine(owner, authoredMinimum, valueRole);
    }

    /// <summary>
    /// A node's outcome set, resolved at publication from the activity's static declarations and its configuration
    /// (ADR 0045 §6; spec 1208 FR-010, FR-011). The same rules drive Studio's ports.
    /// </summary>
    private static IReadOnlyCollection<string> ResolveOutcomes(
        Contracts.ActivityDescriptor registered,
        ExecutableActivityStructure? structure,
        IReadOnlyDictionary<string, RuntimeInputBinding>? inputBindings)
    {
        var outcomes = registered.Outcomes.ToHashSet(StringComparer.Ordinal);
        outcomes.UnionWith(ActivityOutcomeProjection.ForStructure(structure));
        if (registered.ValueOutcomes is { } values)
            ActivityOutcomeProjection.AddLiteralOutcomes(outcomes, inputBindings, values.InputKey, values.UnmatchedOutcome,
                values.SelectsOnEveryCompletion);

        if (outcomes.Count == 0)
            outcomes.Add(ActivityOutcomes.Done);
        return outcomes.ToArray();
    }

    private IReadOnlyCollection<ExecutableChildSlot> CompileChildSlots(
        IEnumerable<ActivityChildProjection> childSlots,
        ActivityTreeProjection projection,
        IReadOnlyDictionary<string, ActivityDefinitionVersion> activityRows,
        IReadOnlyDictionary<string, ExecutableNode> placedActivities,
        IReadOnlyCollection<VariableDefinition> workflowVariables,
        IReadOnlyCollection<InputDefinition> workflowInputs)
    {
        return childSlots
            .Select(slot =>
            {
                var children = slot.Activities.Select(activity => CompileNode(activity, projection, activityRows, placedActivities, workflowVariables, workflowInputs,
                    slot.OutcomeProjections.SingleOrDefault(outcomes => StringComparer.Ordinal.Equals(outcomes.NodeId, activity.NodeId)))).ToArray();
                return new ExecutableChildSlot(slot.Name, children);
            })
            .ToArray();
    }

    /// <summary>
    /// Publication guard against silently mis-compiling a composite. Publication keeps a
    /// structure of UNKNOWN kind opaque (copied through, no children projected) — but a kind the
    /// activity's own catalog design facets declare is not unknown: its handler ships with the
    /// feature that provides the activity, so a missing handler means that feature is disabled or
    /// absent from this shell. Compiling such a node opaquely publishes an executable whose
    /// children were never lowered and that faults confusingly deep in runtime execution
    /// (e.g. a BPMN process publishing while ActivitiesBpmn is disabled).
    /// </summary>
    private void EnsureDeclaredStructureHasHandler(ActivityNode activity, ActivityDefinitionVersion activityVersion, string activityTypeKey)
    {
        var structure = activity.Structure;
        if (structure is null || activityStructureService.HasHandler(structure))
            return;

        var declaredFacet = activityVersion.DesignFacets.FirstOrDefault(facet => StringComparer.Ordinal.Equals(facet.Kind, structure.Kind));
        if (declaredFacet is null)
            return;

        throw new ArgumentException(
            $"Activity node '{activity.NodeId}' carries structure '{structure.Kind}@{structure.SchemaVersion}', which its activity type '{activityTypeKey}' declares as an owned structure contract (declared schema version '{declaredFacet.SchemaVersion}'), " +
            "but no structure handler for that kind is registered in this shell. The feature that provides the activity is disabled or missing; enable it before publishing. " +
            "Compiling the structure as opaque would publish an executable that fails at execution time.");
    }

    private ExecutableActivityStructure? CompileStructure(ActivityNode activity)
    {
        var nodeId = activity.NodeId;
        var structure = activityStructureService.CompileExecutableStructure(activity);
        if (structure is null)
            return null;

        if (structure.Payload.ValueKind != JsonValueKind.Object)
            throw new ArgumentException($"Activity node '{nodeId}' has a non-object executable structure payload.");
        var authored = activityStructureService.ProjectScopedVariables(activity);
        var declarations = inputBindingCompiler.CompileVariableDeclarations(nodeId, authored);
        var iterationValues = activityStructureService.ProjectIterationVariables(activity).Select(value => value.ReferenceKey).ToArray();
        // Preserve the frozen compiled representation of the historical scope-owning structures.
        var legacyDeclarations = CompiledStructureFields.UsesLegacyScopeEncoding(structure) &&
            (declarations.Length != 0 || structure.Payload.TryGetProperty("variables", out var previous) && previous.ValueKind != JsonValueKind.Null)
            ? JsonSerializer.SerializeToElement(declarations, DescriptorPayloadSerializer.Options)
            : (JsonElement?)null;
        return CompiledStructureFields.Compile(structure, declarations, iterationValues, DescriptorPayloadSerializer.Options, legacyDeclarations);
    }

    /// <summary>
    /// Publish-time backstop for the <c>IntrinsicVariableTargetValidator</c> draft guard (#972, PR #971
    /// two-guard pattern): every variable-writing intrinsic must target a variable visible from its scope
    /// (workflow-scope <c>state.Variables</c> or a visible ancestor container's declarations).
    /// Compiling an invisible target would publish an executable that poisons at runtime
    /// ("Set intrinsic ... targets undeclared variable"); publication is refused instead.
    /// </summary>
    public void ValidateIntrinsicVariableTargets(
        WorkflowDefinitionState state,
        IReadOnlyCollection<ActivityNode> nodes,
        int maxDepth = 100)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(nodes);

        var intrinsicTargets = nodes
            .Where(node => node.Intrinsic?.Variable is not null)
            .ToArray();
        if (intrinsicTargets.Length == 0)
            return;

        var visibility = new ScopedVariableResolver(activityStructureService)
            .Resolve(state.Variables, state.RootActivity, maxDepth);
        foreach (var node in intrinsicTargets)
        {
            var reference = node.Intrinsic!.Variable!;
            if (visibility.IsReferenceVisible(node.NodeId, reference))
                continue;

            var scopeId = reference.IsWorkflowScope ? VariableReference.WorkflowScopeId : reference.DeclaringScopeId;
            throw new ArgumentException(
                $"Workflow {node.Intrinsic.Kind} intrinsic node '{node.NodeId}' targets variable '{reference.ReferenceKey}' in scope '{scopeId}', " +
                "which is not visible from this node's scope. Declare the variable on the workflow or on a visible ancestor container before publishing; " +
                "compiling it would publish an executable that fails at execution time.");
        }
    }

    /// <summary>
    /// Compiles the authored workflow-scope variable declarations (<c>state.Variables</c>) into the canonical
    /// executable form carried on <see cref="WorkflowExecutable.WorkflowVariables"/>. These seed the runtime's
    /// root variable frame (scope id <c>"workflow"</c>); the same VF-ACT-005 storage rules and literal-default
    /// requirement apply as for container-structure declarations.
    /// </summary>
    public IReadOnlyCollection<RuntimeVariableDeclaration> CompileWorkflowVariables(IEnumerable<VariableDefinition> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var authored = variables.ToArray();
        var duplicate = authored
            .GroupBy(variable => variable.ReferenceKey, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            throw new ArgumentException($"Workflow variable '{duplicate.Key}' is declared more than once.");

        return authored
            .Select(variable => CompileVariableDeclaration(VariableReference.WorkflowScopeId, variable))
            .ToArray();
    }

    private RuntimeVariableDeclaration CompileVariableDeclaration(string nodeId, VariableDefinition variable) =>
        inputBindingCompiler.CompileVariableDeclaration(nodeId, variable);
}
