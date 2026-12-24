extern alias ActivityContracts;

using Elsa.Expressions.JavaScript.Core.Contracts;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.Validations.Services;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Attributes;
using Elsa.Workflows.Runtime.Core.Background;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Compiles the authored activity tree into the executable node tree and indexes its resume targets.
/// Extracted from <see cref="WorkflowExecutableCompiler"/> (#418): the compiler resolves the source and
/// assembles the artifact, while node/child-slot/structure compilation and [ResumeTarget] reflection live here.
/// Consumes the single-walk <see cref="ActivityTreeProjection"/> so children are never re-projected.
/// </summary>
public sealed class ExecutableNodeCompiler(
    IActivityStructureService activityStructureService,
    IWellKnownTypeRegistry wellKnownTypeRegistry,
    RuntimeInputBindingCompiler inputBindingCompiler,
    RuntimeOutputCaptureCompiler outputCaptureCompiler,
    IEnumerable<IOperatorActivitySchedulingCapabilityProvider>? operatorSchedulingCapabilityProviders = null,
    ValueConversionPlanResolver? conversionPlanResolver = null,
    ScriptVariableReadResolver? scriptVariableReadResolver = null,
    IEnumerable<RuntimeActivityRegistration>? installedActivities = null)
{
    private readonly IJavaScriptScriptOutcomeAnalyzer? _scriptOutcomeAnalyzer;

    public ExecutableNodeCompiler(IActivityStructureService activityStructureService, IWellKnownTypeRegistry wellKnownTypeRegistry,
        RuntimeInputBindingCompiler inputBindingCompiler, RuntimeOutputCaptureCompiler outputCaptureCompiler,
        IEnumerable<IOperatorActivitySchedulingCapabilityProvider>? operatorSchedulingCapabilityProviders,
        ValueConversionPlanResolver? conversionPlanResolver, ScriptVariableReadResolver? scriptVariableReadResolver,
        IJavaScriptScriptOutcomeAnalyzer? scriptOutcomeAnalyzer,
        IEnumerable<RuntimeActivityRegistration>? installedActivities = null)
        : this(activityStructureService, wellKnownTypeRegistry, inputBindingCompiler, outputCaptureCompiler,
            operatorSchedulingCapabilityProviders, conversionPlanResolver, scriptVariableReadResolver, installedActivities)
    {
        _scriptOutcomeAnalyzer = scriptOutcomeAnalyzer;
    }

    internal ExecutableNodeCompiler WithInputBindingCompiler(RuntimeInputBindingCompiler compiler) =>
        new(activityStructureService, wellKnownTypeRegistry, compiler, outputCaptureCompiler,
            operatorSchedulingCapabilityProviders, conversionPlanResolver, scriptVariableReadResolver, _scriptOutcomeAnalyzer,
            _installedActivities) { _workflowOutputTypes = _workflowOutputTypes, InstalledRegistry = InstalledRegistry };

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

    private readonly IReadOnlyCollection<IOperatorActivitySchedulingCapabilityProvider> _operatorSchedulingCapabilityProviders =
        (operatorSchedulingCapabilityProviders ?? []).ToArray();

    private readonly RuntimeActivityRegistration[] _installedActivities = installedActivities?.ToArray() ?? [];

    private readonly ValueConversionPlanResolver _conversionPlanResolver = conversionPlanResolver ?? new(wellKnownTypeRegistry: wellKnownTypeRegistry);

    internal RuntimeInputBindingCompiler ConversionCompilerFor(ExecutableNode node, Elsa.Expressions.Core.Contracts.IExecutionWarningSink? warnings, string nodeId)
    {
        var registration = ClrActivityTypeResolver.ResolveRegistration(InstalledRegistry, node.ActivityType, node.ActivityTypeVersion);
        var bindingRegistration = InstalledRegistry?.Find(node.ActivityType, node.ActivityTypeVersion);
        var pinnedInputs = node.ActivityContract?.Inputs.Values.Where(input => !input.IsStructureInput).Select(input => input.Key)
            ?? node.InputBindings.Keys;
        RequirePinnedBindingInputs(bindingRegistration, node.ActivityTypeVersion, nodeId, pinnedInputs);
        return inputBindingCompiler.WithConversionBoundary(
            ClrActivityTypeResolver.Resolve(wellKnownTypeRegistry, node.Descriptor, node.ActivityTypeVersion, _installedActivities, registration),
            warnings, nodeId, bindingRegistration);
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
        var catalogActivityType = activityVersion.Definition?.ActivityTypeKey
            ?? throw new ArgumentException($"Activity version '{activityVersion.Id}' did not include its activity definition.");
        var registration = ClrActivityTypeResolver.ResolveRegistration(InstalledRegistry, catalogActivityType, activityVersion.Version);
        var clrActivityType = ClrActivityTypeResolver.Resolve(wellKnownTypeRegistry, descriptor, activityVersion.Version, _installedActivities, registration);
        var activityType = clrActivityType is null
            ? catalogActivityType
            : ActivityTypeMetadata.GetDeclaredActivityType(clrActivityType) ?? catalogActivityType;
        // Registry-backed CLR implementations pin the catalog SemVer. Other source templates retain their consumer contract version.
        var pinnedVersion = descriptor.ConsumerKey == Contracts.ActivityRegistry.CatalogConsumer ||
            clrActivityType?.GetCustomAttribute<ActivityAttribute>(inherit: false)?.Type is not null
            ? activityVersion.Version
            : activityVersion.ConsumerSchemaVersion;
        var activity = new ActivityNode("root", activityVersion.Id, [], []);
        var activityContract = BuildActivityContract(activity, activityVersion, inputDefinitions,
            clrActivityType, activityType, structure: null, contractVersion: pinnedVersion);

        return new ExecutableNode(
            executableNodeId: activity.NodeId,
            authoredActivityId: activity.NodeId,
            activityType: activityType,
            activityTypeVersion: pinnedVersion,
            descriptor: descriptor,
            inputBindings: new Dictionary<string, RuntimeInputBinding>(StringComparer.Ordinal),
            outputCaptures: new Dictionary<string, RuntimeOutputCapture>(StringComparer.Ordinal),
            metadata: ScriptResultMetadata.Pin(clrActivityType?.GetCustomAttribute<ActivityScriptOutcomesAttribute>(inherit: true)?.ScriptInputKey,
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), _scriptOutcomeAnalyzer, consumed: false, activityId: activity.NodeId),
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

        var catalogActivityType = activityVersion.Definition?.ActivityTypeKey
            ?? throw new ArgumentException($"Activity version '{activity.ActivityVersionId}' did not include its activity definition.");
        var registration = ClrActivityTypeResolver.ResolveRegistration(InstalledRegistry, catalogActivityType, activityVersion.Version);
        var clrActivityType = ClrActivityTypeResolver.Resolve(wellKnownTypeRegistry, descriptor, activityVersion.Version, _installedActivities, registration);
        var activityType = clrActivityType is null
            ? catalogActivityType
            : ActivityTypeMetadata.GetDeclaredActivityType(clrActivityType) ?? catalogActivityType;
        var projectedInputs = ProjectInputs(activity, inputDefinitions, activityStructureService.ProjectInputs(activity));
        projectedInputs.States = LowerWorkflowInputReads(projectedInputs.States, workflowInputs);
        RuntimeInputBindingCompiler.EnsureSecretBindingsAdmissible(activity.NodeId, descriptor, projectedInputs.States, () => clrActivityType);
        // Preserve the pinned catalog carrier. Conversion follows the compatible registration selected at execution.
        var bindingRegistration = InstalledRegistry?.Find(catalogActivityType, activityVersion.Version);
        RequirePinnedBindingInputs(bindingRegistration, activityVersion.Version, activity.NodeId,
            inputDefinitions.Where(input => !projectedInputs.StructureKeys.Contains(input.ReferenceKey)).Select(input => input.ReferenceKey));
        var inputBindings = PinScriptReads(
            activity.NodeId,
            inputBindingCompiler.WithConversionBoundary(clrActivityType,
                _conversionWarnings.TryGetValue(projection, out var conversionWarnings) ? conversionWarnings : null, activity.NodeId, bindingRegistration)
                .CompileAll(activity.NodeId, projectedInputs.Definitions, projectedInputs.States),
            projection,
            clrActivityType?.GetCustomAttribute<ActivityScriptOutcomesAttribute>(inherit: true)?.ScriptInputKey,
            out var bodyReadPlan,
            out var bodyWritePlan);
        RequireFittingReads(activity.NodeId, inputBindings, projection, workflowVariables, workflowInputs);
        var childSlots = CompileChildSlots(activityType, activity.NodeId, projection.ChildProjections(activity), projection, activityRows, placedActivities, workflowVariables, workflowInputs);
        var executionType = clrActivityType is not null && ActivityTypeMetadata.IsTrigger(clrActivityType)
            ? TriggerNodeMetadata.TriggerExecutionType
            : activityVersion.ExecutionType.ToString();
        EnsureDeclaredStructureHasHandler(activity, activityVersion, catalogActivityType);
        var structure = CompileStructure(activity);
        var registeredState = DeclaresRegisteredWorkflowState(descriptor);
        if (registeredState && (activityVersion.ExecutionType is ActivityExecutionType.Trigger or ActivityExecutionType.Job || structure is not null ||
            childSlots.Count > 0 || activity.ExecutionPlacement == ActivityExecutionPlacement.Background ||
            descriptor.Payload.TryGetProperty("background", out var background) && background.ValueKind == JsonValueKind.Object))
            throw new ArgumentException($"VF-STATE-002: Node '{activity.NodeId}' must be an inline leaf to access workflow state.");
        var activityContract = BuildActivityContract(activity with { Inputs = projectedInputs.States }, activityVersion, projectedInputs.Definitions,
            clrActivityType, activityType, structure, inputBindings: inputBindings, outcomeProjection: outcomeProjection,
            structureInputKeys: projectedInputs.StructureKeys);

        if (activity.ExecutionPlacement == ActivityExecutionPlacement.Background)
            EnsureBackgroundEligible(new BackgroundEligibilitySubject(activity.NodeId)
            {
                ActivityType = clrActivityType,
                HasStructure = structure is not null,
                HasChildren = childSlots.Count > 0,
                Contract = activityContract,
                InputBindings = inputBindings
            });

        EnsureConnectedOutcomesDeclared(activity, childSlots);
        EnsureOutcomeSelectionGuaranteed(activity, clrActivityType, activityType, activityContract, outcomeProjection);

        var declaresState = clrActivityType is not null && Elsa.Activities.Runtime.Core.Attributes.AccessesWorkflowStateAttribute.IsDeclaredBy(clrActivityType);
        if (activityContract?.AccessesWorkflowState == true && structure is not null && (declaresState || (bodyWritePlan?.WorkflowState.AccessesState ?? true)))
            throw new ArgumentException($"VF-STATE-002: Structural node '{activity.NodeId}' cannot access workflow state from its body.");

        var outputCaptures = CompileOutputCaptures(activity, activityContract, workflowVariables);
        var scriptInputKey = clrActivityType?.GetCustomAttribute<ActivityScriptOutcomesAttribute>(inherit: true)?.ScriptInputKey;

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
                    CompileNodeMetadata(activity.NodeId, executionType, clrActivityType, activity.LostUpdateMode, activity.DisableBackgroundInputRefresh),
                    projectedInputs.Definitions,
                    inputBindings,
                    activityContract,
                    workflowVariables,
                    bodyWritePlan,
                    clrActivityType is not null && VariableReferenceTypes.DeclaresAccessesUndeclaredVariables(clrActivityType),
                    declaresState || registeredState),
                bodyReadPlan), _scriptOutcomeAnalyzer, outputCaptures.ContainsKey("result"), activity.NodeId),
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

    internal static bool DeclaresRegisteredWorkflowState(RuntimeActivityDescriptor descriptor) =>
        descriptor.ConsumerKey == "elsa.activity-registry" && descriptor.Payload.ValueKind == JsonValueKind.Object &&
        descriptor.Payload.TryGetProperty("accessesWorkflowState", out var state) && state.ValueKind == JsonValueKind.True;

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

    private static Dictionary<string, string> CompileNodeMetadata(string nodeId, string executionType, Type? clrActivityType, LostUpdateMode nodeLostUpdateMode, bool disableBackgroundInputRefresh = false)
    {
        var metadata = new Dictionary<string, string>
        {
            ["authoredNodeId"] = nodeId,
            [TriggerNodeMetadata.ExecutionTypeKey] = executionType
        };

        // Spec 1221 FR-012: strict read-modify-write is an opt-in, by the activity type's declaration or the node's
        // setting (set through the design API). Either one opts the node in; the default mode is pinned by the key's
        // absence.
        if (nodeLostUpdateMode == LostUpdateMode.Fault ||
            clrActivityType?.GetCustomAttribute<ActivityLostUpdateModeAttribute>(inherit: true)?.Mode == LostUpdateMode.Fault)
            metadata[RuntimeMetadataKeys.LostUpdateMode] = RuntimeMetadataKeys.LostUpdateModeFault;
        // Spec 1221 FR-019: the node's opt-out of the background admission refresh; refresh on is pinned by absence.
        if (disableBackgroundInputRefresh)
            metadata[RuntimeMetadataKeys.BackgroundInputRefresh] = RuntimeMetadataKeys.BackgroundInputRefreshOff;

        // Spec 258 R-3: how the node handles faults below it, read by the runtime without constructing the activity.
        if (StructuralFaultHandling(clrActivityType) is { } faultHandling)
            metadata[RuntimeMetadataKeys.StructuralFaultHandling] = faultHandling;
        // #3135: whether rescheduling a faulted child the node already evaluated may reach it, read at preflight.
        if (clrActivityType is not null && typeof(IRuntimeAcceptsRescheduledFaultedChild).IsAssignableFrom(clrActivityType))
            metadata[RuntimeMetadataKeys.AcceptsRescheduledFaultedChild] = "true";
        if (clrActivityType?.GetCustomAttribute<ActivityChildControlConsumerAttribute>() is { } control)
        {
            if (!typeof(IRuntimeStructuralActivity).IsAssignableFrom(clrActivityType) ||
                !typeof(IRuntimeActivityChildControlConsumer).IsAssignableFrom(clrActivityType))
                throw new InvalidOperationException("A child-control declaration requires a structural control consumer.");
            metadata[RuntimeMetadataKeys.ChildControlConsumerKey] = control.Key;
            metadata[RuntimeMetadataKeys.ChildControlConsumerVersion] = control.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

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

    private static string? StructuralFaultHandling(Type? clrActivityType)
    {
        if (clrActivityType is null)
            return null;
        if (typeof(IRuntimeActivityDescendantFaultHandler).IsAssignableFrom(clrActivityType))
            return RuntimeMetadataKeys.StructuralFaultHandlingDescendant;
        if (typeof(IRuntimeActivityChildFaultHandler).IsAssignableFrom(clrActivityType) ||
            typeof(IRuntimeActivityChildOutcomeHandler).IsAssignableFrom(clrActivityType))
            return RuntimeMetadataKeys.StructuralFaultHandlingChild;
        return null;
    }

    // ADR 0093 decision 3: the eligibility component decides; publication only refuses what it reports.
    private static void EnsureBackgroundEligible(BackgroundEligibilitySubject subject)
    {
        if (BackgroundEligibility.CheckPublication(subject) is { } refusal)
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
        Elsa.Activities.Runtime.Core.Models.ActivityContract? activityContract,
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
                    IsNullable: input.Key == WorkflowIntrinsicInputKeys.Value && inputBindingCompiler.AuthoredAllowsNull(input.Value) ||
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
            childSlots: CompileChildSlots(activityType, activity.NodeId, projection.ChildProjections(activity), projection, activityRows, placedActivities, workflowVariables, workflowInputs),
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
            declarations = owner is null ? [] : activityStructureService.ProjectScopedVariables(owner);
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

    // Catalog reconciliation writes registered descriptors through the composed payload serializer,
    // whose built-in enum converter uses member names.
    private static readonly JsonSerializerOptions RegistryDescriptorOptions = new(DescriptorPayloadSerializer.Options)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static Contracts.ActivityDescriptor? ReadRegistryDescriptor(ActivityDefinitionVersion version, string typeKey)
    {
        if (version.ConsumerKey != Contracts.ActivityRegistry.CatalogConsumer)
            return null;

        var message = $"Activity version '{version.Id}' has an invalid registered descriptor.";
        if (version.ConsumerSchemaVersion != RuntimeActivityDescriptor.InitialSchemaVersion)
            throw new ArgumentException(message);

        Contracts.ActivityDescriptor? descriptor;
        try
        {
            descriptor = version.DescriptorPayload.Deserialize<Contracts.ActivityDescriptor>(RegistryDescriptorOptions);
        }
        catch (JsonException error)
        {
            throw new ArgumentException(message, error);
        }

        if (descriptor is null || descriptor.Type != typeKey || descriptor.Version != version.Version ||
            descriptor.Inputs is null || descriptor.Outputs is null || descriptor.Outcomes is null ||
            descriptor.Result is null && descriptor.Outputs.Count > 0)
            throw new ArgumentException(message);
        return descriptor;
    }

    private static TypeReference RegistryType(string alias, string? shape)
    {
        if (string.IsNullOrWhiteSpace(alias))
            throw new ArgumentException("A registered result requires a type alias.");
        if (shape is null)
            return new(alias);
        if (!Enum.TryParse<CollectionKind>(shape, ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
            throw new ArgumentException($"Registered result collection shape '{shape}' is invalid.");
        return new(alias, kind);
    }

    private static Elsa.Activities.Runtime.Core.Models.ActivityContract? BuildActivityContract(
        ActivityNode activity,
        ActivityDefinitionVersion activityVersion,
        IReadOnlyCollection<InputDefinition> inputDefinitions,
        Type? activityType,
        string activityTypeKey,
        ExecutableActivityStructure? structure,
        IReadOnlyDictionary<string, RuntimeInputBinding>? inputBindings = null,
        ActivityChildOutcomeProjection? outcomeProjection = null,
        IReadOnlySet<string>? structureInputKeys = null,
        string? contractVersion = null)
    {
        var registered = ReadRegistryDescriptor(activityVersion, activityTypeKey);
        var resultType = activityType is null || registered is not null ? null : FindTypedActivityResult(activityType);
        var resultReference = registered?.Result is { } result
            ? RegistryType(result.Type, result.CollectionKind)
            : resultType is null ? null : TypeReferenceFactory.FromClrType(resultType, TypeAliasConvention.CanonicalAlias);
        if (resultReference is null)
            return null;

        var inputStates = activity.Inputs.ToDictionary(input => input.ReferenceKey, StringComparer.Ordinal);
        var inputs = inputDefinitions.Select(input =>
        {
            inputStates.TryGetValue(input.ReferenceKey, out var state);
            // Spec 1231 FR-022: a variable-reference input pins the variable it names, never a value; its value type and
            // direction are its reference facts.
            if (RuntimeInputBindingCompiler.IsVariableReferenceInput(input))
            {
                return new Elsa.Activities.Runtime.Core.Models.ActivityInputContract(
                    input.ReferenceKey,
                    input.Name,
                    new ValueTypeDescriptor(VariableReferenceTypes.Alias),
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

            return new Elsa.Activities.Runtime.Core.Models.ActivityInputContract(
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

        var projections = registered is not null
            ? registered.Outputs.Select(output => Projection(output.Key, output.Path ?? "$",
                RegistryType(output.Type, output.CollectionKind), output.IsRequired, output.SourceRepresentation)).ToArray()
            : resultType!.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(property => (Property: property, Attribute: property.GetCustomAttribute<OutputAttribute>(inherit: true)))
                .Where(candidate => candidate.Attribute is not null)
                .Select(candidate =>
                {
                    var attribute = candidate.Attribute!;
                    return Projection(attribute.Key ?? candidate.Property.Name,
                        attribute.Path ?? JsonNamingPolicy.CamelCase.ConvertName(candidate.Property.Name),
                        TypeReferenceFactory.FromClrType(candidate.Property.PropertyType, TypeAliasConvention.CanonicalAlias),
                        attribute.IsRequired, attribute.HasSourceRepresentation ? attribute.SourceRepresentation : null);
                }).ToArray();
        var outcomes = ResolveOutcomes(activityType, registered, structure, inputBindings).ToHashSet(StringComparer.Ordinal);
        if (outcomeProjection is not null && StringComparer.Ordinal.Equals(outcomeProjection.ActivityTypeKey, activityTypeKey))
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

        var descriptorKind = registered is null ? typeof(ClrActivityDescriptor).FullName! : Contracts.ActivityRegistry.CatalogConsumer;
        return new Elsa.Activities.Runtime.Core.Models.ActivityContract(
            activityTypeKey,
            contractVersion ?? activityVersion.Version,
            descriptorKind,
            activityVersion.DescriptorPayload,
            inputs,
            new ActivityResultContract(
                ValueTypeDescriptor.FromTypeReference(resultReference),
                isRequired: true,
                resultPolicy,
                projections,
                ValueRepresentationDefaults.Infer(ValueTypeDescriptor.FromTypeReference(resultReference))),
            outcomes,
            new ActivityActivationRequirement(descriptorKind, registered?.Type ??
                activityType!.GetCustomAttribute<ActivityAttribute>(inherit: false)?.Type ?? TypeAliasConvention.CanonicalAlias(activityType!)),
            registered is null ? ResolveSideEffectProfile(activityType!) :
                registered.SideEffects == Contracts.SideEffectProfile.ReplaySafe ? SideEffectProfile.ReplaySafe : SideEffectProfile.External,
            supportsBackgroundExecution: registered is null
                ? activityType!.IsDefined(typeof(BackgroundExecutionSafeAttribute), inherit: true)
                : registered.Background is not null,
            accessesUndeclaredVariables: registered is null && VariableReferenceTypes.AccessesUndeclaredVariables(activityType!),
            accessesWorkflowState: registered?.AccessesWorkflowState ?? AccessesWorkflowStateAttribute.IsAccessedBy(activityType!));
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

    /// <summary>
    /// <c>VF-AUTH-013</c> (spec 1208 FR-002b): a node whose pinned outcome set has no <c>Done</c> must belong to an activity
    /// that selects an outcome on every successful completion, or an unspecified completion would fault at run time.
    /// </summary>
    private static void EnsureOutcomeSelectionGuaranteed(
        ActivityNode activity,
        Type? clrActivityType,
        string activityTypeKey,
        Elsa.Activities.Runtime.Core.Models.ActivityContract? contract,
        ActivityChildOutcomeProjection? outcomeProjection)
    {
        if (contract is null || clrActivityType is null || contract.Outcomes.Contains(ActivityOutcomes.Done, StringComparer.Ordinal))
            return;
        if (clrActivityType.IsDefined(typeof(SelectsOutcomeOnEveryCompletionAttribute), inherit: true))
            return;
        if (clrActivityType.GetCustomAttribute<ActivityValueOutcomesAttribute>(inherit: true) is { SelectsOnEveryCompletion: true })
            return;
        if (outcomeProjection is not null && StringComparer.Ordinal.Equals(outcomeProjection.ActivityTypeKey, activityTypeKey))
            return;

        throw new ArgumentException(
            $"VF-AUTH-013: Activity node '{activity.NodeId}' ({activityTypeKey}) has no 'Done' outcome, and its activity does not guarantee that every " +
            "successful completion selects one of its outcomes, so a completion without a selection would fault. Declare 'Done' on the activity, " +
            "or select an outcome on every path and mark it [SelectsOutcomeOnEveryCompletion].");
    }

    // The rule is shared with the design-time ActivitySideEffectProfileReader (spec 261 FR-513).
    private static SideEffectProfile ResolveSideEffectProfile(Type activityType) => ActivitySideEffectProfiles.Of(activityType);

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
        Type? activityType,
        Contracts.ActivityDescriptor? registered,
        ExecutableActivityStructure? structure,
        IReadOnlyDictionary<string, RuntimeInputBinding>? inputBindings)
    {
        var outcomes = (registered?.Outcomes ?? activityType?.GetCustomAttributes<ActivityOutcomeAttribute>(inherit: true)
            .Select(attribute => attribute.Key) ?? []).ToHashSet(StringComparer.Ordinal);
        var declaration = activityType?.GetCustomAttribute<ActivityValueOutcomesAttribute>(inherit: true);

        outcomes.UnionWith(ActivityOutcomeProjection.ForStructure(structure));
        if (declaration is not null)
            ActivityOutcomeProjection.AddLiteralOutcomes(outcomes, inputBindings, declaration.InputKey, declaration.UnmatchedOutcome,
                declaration.SelectsOnEveryCompletion);
        else if (registered?.ValueOutcomes is { } values)
            ActivityOutcomeProjection.AddLiteralOutcomes(outcomes, inputBindings, values.InputKey, values.UnmatchedOutcome,
                values.SelectsOnEveryCompletion);

        if (outcomes.Count == 0)
            outcomes.Add(ActivityOutcomes.Done);
        return outcomes.ToArray();
    }

    private static Type? FindTypedActivityResult(Type activityType)
    {
        var contracts = activityType.GetInterfaces()
            .Where(candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IActivityResult<>))
            .Select(candidate => candidate.GetGenericArguments()[0])
            .Distinct()
            .ToArray();

        return contracts.Length switch
        {
            0 => null,
            1 => contracts[0],
            _ => throw new ArgumentException($"Activity type '{activityType.FullName}' declares more than one atomic result type.")
        };
    }

    private IReadOnlyCollection<ExecutableChildSlot> CompileChildSlots(
        string parentActivityType,
        string parentExecutableNodeId,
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
                var context = new OperatorActivitySchedulingCapabilityCompilationContext(
                    parentActivityType,
                    parentExecutableNodeId,
                    slot.Name,
                    children.Select(child => child.ExecutableNodeId).ToArray());
                var capabilities = _operatorSchedulingCapabilityProviders
                    .Select(provider => provider.TryDescribe(context, out var capability) ? capability : null)
                    .Where(capability => capability is not null)
                    .ToArray();
                if (capabilities.Length > 1)
                    throw new InvalidOperationException($"More than one operator-scheduling capability provider matched '{parentActivityType}' slot '{slot.Name}'.");

                return new ExecutableChildSlot(slot.Name, children, capabilities.SingleOrDefault());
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
        if (authored.Count(variable => variable.CaptureAssignments) > 1)
            throw new ArgumentException("Only one workflow-root variable can enable assignment capture.");

        return authored
            .Select(variable => CompileVariableDeclaration(VariableReference.WorkflowScopeId, variable))
            .ToArray();
    }

    private RuntimeVariableDeclaration CompileVariableDeclaration(string nodeId, VariableDefinition variable) =>
        inputBindingCompiler.CompileVariableDeclaration(nodeId, variable);

    public IReadOnlyDictionary<string, WorkflowExecutableResumeTarget> BuildResumeTargets(
        ExecutableNode root,
        IReadOnlySet<string>? precompiledNodeIds = null)
    {
        // Index [ResumeTarget] handlers declared by each node's activity CLR type into the executable's
        // resume-target map. Suspending activities (e.g. Delay) create a durable bookmark against a resume
        // target id; the CreateBookmark handler validates that id against this map, and the resume handler
        // reflects the matching method back at resume time. Activities without resume targets (all existing
        // activities) contribute nothing, so the map stays empty for them.
        var resumeTargets = new Dictionary<string, WorkflowExecutableResumeTarget>(StringComparer.Ordinal);
        var installedKeys = InstalledRegistry?.All.Select(registration => registration.Descriptor.Type).ToHashSet(StringComparer.Ordinal);

        foreach (var node in root.DescendantsAndSelf())
        {
            if (precompiledNodeIds?.Contains(node.ExecutableNodeId) == true)
                continue;
            var activityType = ResumeTargetDeclaration(node, installedKeys);
            if (activityType is null)
                continue;

            foreach (var method in activityType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var attribute = method.GetCustomAttribute<ResumeTargetAttribute>();
                if (attribute is null)
                    continue;

                ValidateResumeTargetSignature(activityType, method);

                // Node-scoped resume-target ids (lifting the one-instance-per-workflow limit): the map key
                // embeds the executable node id, so multiple instances of the same resume-target activity
                // (e.g. two Delay nodes, or two synthesized BPMN timer catch events) coexist. Activities keep
                // registering by their local attribute id — the resume resolver falls back to matching
                // (ExecutableNodeId, LocalResumeTargetId), the same rescoped shape the template placer emits.
                var localResumeTargetId = attribute.ResumeTargetId;
                var resumeTargetId = WorkflowExecutableResumeTarget.ComposeScopedId(node.ExecutableNodeId, localResumeTargetId);
                if (resumeTargets.TryGetValue(resumeTargetId, out var existing))
                    throw new ArgumentException(
                        $"Resume target '{localResumeTargetId}' is declared more than once by executable node '{existing.ExecutableNodeId}'. A resume target id must be unique within one activity type.");

                resumeTargets[resumeTargetId] = new WorkflowExecutableResumeTarget(
                    ResumeTargetId: resumeTargetId,
                    ExecutableNodeId: node.ExecutableNodeId,
                    HandlerKey: method.Name,
                    Metadata: new Dictionary<string, string>(StringComparer.Ordinal),
                    LocalResumeTargetId: localResumeTargetId);
            }
        }

        return resumeTargets;
    }

    private Type? ResumeTargetDeclaration(ExecutableNode node, IReadOnlySet<string>? installedKeys)
    {
        if (node.Descriptor.ConsumerKey == WellKnownRuntimeActivityConsumers.ClrActivity && installedKeys?.Contains(node.ActivityType) == true)
            return ClrActivityTypeResolver.ResolveRegisteredDeclaration(wellKnownTypeRegistry, node, InstalledRegistry);

        var legacy = ClrActivityTypeResolver.Resolve(wellKnownTypeRegistry, node.Descriptor, node.ActivityTypeVersion, _installedActivities);
        return legacy ?? (wellKnownTypeRegistry.TryGetTypeOrDefault(node.ActivityType, out var aliasedActivity) && aliasedActivity != typeof(object)
            ? aliasedActivity : null);
    }

    private static void ValidateResumeTargetSignature(Type activityType, MethodInfo method)
    {
        if (IsTypedStatefulResumeTarget(activityType, method))
            return;

        var parameters = method.GetParameters();
        var hasSupportedParameter =
            parameters.Length == 0 ||
            parameters.Length == 1 && (parameters[0].ParameterType == typeof(IActivityExecutionContext) || parameters[0].ParameterType == typeof(JsonElement));
        var hasSupportedReturn =
            method.ReturnType == typeof(void) ||
            method.ReturnType == typeof(Task) ||
            method.ReturnType == typeof(ValueTask);

        if (!hasSupportedParameter || !hasSupportedReturn)
            throw new ArgumentException(
                $"Resume target method '{activityType.FullName}.{method.Name}' has an unsupported signature. A legacy resume target must take no parameters or a single {nameof(IActivityExecutionContext)}/{nameof(JsonElement)} parameter and return void, Task, or ValueTask; a typed stateful target must match IStatefulActivity<TResult,TState,TTrigger>.ResumeAsync.");
    }

    private static bool IsTypedStatefulResumeTarget(Type activityType, MethodInfo method)
    {
        var parameters = method.GetParameters();
        if (parameters.Length != 1 ||
            !parameters[0].ParameterType.IsGenericType ||
            parameters[0].ParameterType.GetGenericTypeDefinition() != typeof(ActivityResumeContext<,>) ||
            !method.ReturnType.IsGenericType ||
            method.ReturnType.GetGenericTypeDefinition() != typeof(ValueTask<>))
            return false;

        var transitionType = method.ReturnType.GetGenericArguments()[0];
        if (!transitionType.IsGenericType || transitionType.GetGenericTypeDefinition() != typeof(ActivityTransition<,>))
            return false;

        var contextArguments = parameters[0].ParameterType.GetGenericArguments();
        var transitionArguments = transitionType.GetGenericArguments();
        return activityType.GetInterfaces()
            .Where(candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IStatefulActivity<,,>))
            .Select(candidate => candidate.GetGenericArguments())
            .Any(contractArguments =>
                contractArguments[0] == transitionArguments[0] &&
                contractArguments[1] == transitionArguments[1] &&
                contractArguments[1] == contextArguments[0] &&
                contractArguments[2] == contextArguments[1]);
    }
}
