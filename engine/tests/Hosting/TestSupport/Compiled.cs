using Elsa.Workflows.Engine.Serving;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;

namespace Elsa.Workflows.Engine.Hosting.TestSupport;

/// <summary>
/// Compiled executables, as <c>WorkflowExecutableCompiler</c> writes them: CLR activities by their catalog type keys,
/// intrinsics by their kind, structures and descriptors in the activity modules' payload shapes, and bindings by source.
/// </summary>
public static partial class Compiled
{
    public const string ArtifactId = "artifact-7";
    public const string DefinitionId = "orders";
    public const string WorkflowScope = VariableReference.WorkflowScopeId;

    public static readonly ValueProtectionPolicy SavedInline = ValueProtectionPolicy.InstanceInline;

    public static class Types
    {
        public const string Sequence = "Elsa.Sequence";
        public const string If = "Elsa.If";
        public const string Switch = "Elsa.Switch";
        public const string For = "Elsa.For";
        public const string ForEach = "Elsa.ForEach";
        public const string While = "Elsa.While";
        public const string Do = "Elsa.Do";
        public const string Parallel = "Elsa.Parallel";
        public const string Flowchart = "Elsa.Flowchart";
        public const string Complete = "Elsa.Complete";
        public const string WriteLine = "Elsa.WriteLine";
        public const string WriteLines = "Elsa.WriteLines";
        public const string Break = "Elsa.Break";
        public const string Inline = "Elsa.Inline";
        public const string Event = "Elsa.Event";
        public const string Fault = "Elsa.Fault";
        public const string Delay = "Elsa.Delay";
        public const string Timer = "Elsa.Timer";
        public const string Dispatch = "Elsa.DispatchWorkflow";
        public const string HttpEndpoint = "Elsa.HttpEndpoint";
        public const string SendHttpRequest = "Elsa.SendHttpRequest";
        public const string WriteHttpResponse = "Elsa.WriteHttpResponse";
        public const string RunJavaScript = "Elsa.RunJavaScript";
        public const string PublishEvent = "Elsa.PublishEvent";
        public const string CompensationScope = "Elsa.CompensationScope";
    }

    public static WorkflowExecutable Executable(ExecutableNode root, params RuntimeVariableDeclaration[] variables) =>
        ExecutableOf(ArtifactId, DefinitionId, root, variables);

    /// <summary>The same executable with the UndefinedAsNull policy (spec 1232) set.</summary>
    public static WorkflowExecutable WithUndefinedAsNull(WorkflowExecutable model, bool undefinedAsNull) =>
        new(model.Identity, model.RootActivity, model.CreatedAt, model.CompatibilityMetadata, model.InputContract,
            model.Dependencies, model.RuntimeRequirements, model.StorageDriverRequirements, model.IncidentStrategy, model.PersistenceMode,
            model.WorkflowVariables, new WorkflowValuePolicies(UndefinedAsNull: undefinedAsNull));

    /// <summary>The same executable with other value policies (spec 1232) pinned.</summary>
    public static WorkflowExecutable WithValuePolicies(WorkflowExecutable model, WorkflowValuePolicies policies) =>
        new(model.Identity, model.RootActivity, model.CreatedAt, model.CompatibilityMetadata, model.InputContract,
            model.Dependencies, model.RuntimeRequirements, model.StorageDriverRequirements, model.IncidentStrategy, model.PersistenceMode,
            model.WorkflowVariables, policies);

    /// <summary>The same executable with another incident strategy pinned (#6727).</summary>
    public static WorkflowExecutable WithIncidentStrategy(WorkflowExecutable model, IncidentStrategyReference strategy) =>
        new(model.Identity, model.RootActivity, model.CreatedAt, model.CompatibilityMetadata, model.InputContract,
            model.Dependencies, model.RuntimeRequirements, model.StorageDriverRequirements, strategy, model.PersistenceMode,
            model.WorkflowVariables, model.ValuePolicies);

    /// <summary>The same executable, declaring these workflow inputs.</summary>
    public static WorkflowExecutable WithInputs(WorkflowExecutable model, params WorkflowDeclaredInput[] inputs) =>
        new(model.Identity, model.RootActivity, model.CreatedAt, model.CompatibilityMetadata,
            new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion, inputs),
            model.Dependencies, model.RuntimeRequirements, model.StorageDriverRequirements, model.IncidentStrategy, model.PersistenceMode,
            model.WorkflowVariables, model.ValuePolicies, model.OutputStorageDrivers, model.ValueRecording);

    /// <summary>The same executable, published with the choice to record its values.</summary>
    public static WorkflowExecutable WithValueRecording(WorkflowExecutable model, int? retentionDays = null) =>
        new(model.Identity, model.RootActivity, model.CreatedAt, model.CompatibilityMetadata, model.InputContract,
            model.Dependencies, model.RuntimeRequirements, model.StorageDriverRequirements, model.IncidentStrategy, model.PersistenceMode,
            model.WorkflowVariables, model.ValuePolicies, model.OutputStorageDrivers, new ValueRecordingPolicy(retentionDays));

    /// <summary>The same executable, published with an activation strategy.</summary>
    public static WorkflowExecutable WithActivationStrategy(WorkflowExecutable model, string strategy, PersistenceMode? mode = null) =>
        new(model.Identity, model.RootActivity, model.CreatedAt, model.CompatibilityMetadata, model.InputContract,
            model.Dependencies, model.RuntimeRequirements, model.StorageDriverRequirements, model.IncidentStrategy, mode ?? model.PersistenceMode,
            model.WorkflowVariables, model.ValuePolicies, model.OutputStorageDrivers, model.ValueRecording, strategy);

    public static Elsa.Workflows.Engine.Model.Workflow MapShipped(WorkflowExecutable executable, EngineHostCapabilities? capabilities = null,
        params Elsa.Activities.ActivityRegistration[] additional) =>
        NativeExecutableMapper.Map(executable, capabilities ?? EngineHostCapabilities.All, null,
            activityRegistry: FixtureActivityRegistry(capabilities ?? EngineHostCapabilities.All, additional: additional));

    public static WorkflowExecutable ExecutableOf(string artifactId, string definitionId, ExecutableNode root, params RuntimeVariableDeclaration[] variables) =>
        new(new WorkflowExecutableIdentity(artifactId, definitionId, $"{definitionId}-version", "1", $"sha256:{artifactId}"), root,
            DateTimeOffset.UnixEpoch, new Dictionary<string, string>(),
            inputContract: null, dependencies: null, runtimeRequirements: null, storageDriverRequirements: null,
            new IncidentStrategyReference("Fault", "1"), workflowVariables: variables);

    public static RuntimeVariableDeclaration Variable(string key, string name, object? initial = null, string alias = "Object") =>
        new(key, name, new ValueTypeDescriptor(alias), SavedInline, initial is null ? null : Literal(name, initial, alias));

    /// <summary>A variable whose value the storage driver under <paramref name="driver"/> keeps.</summary>
    public static RuntimeVariableDeclaration StoredVariable(string driver, string key, string name, object? initial = null, string alias = "Object") =>
        new(key, name, new ValueTypeDescriptor(alias), SavedInline, initial is null ? null : Literal(name, initial, alias)) { StorageDriverKey = driver };

    /// <summary>The version of a built-in activity that declares none of its own: that of the build under test.</summary>
    public static readonly string BuiltInVersion =
        typeof(ActivityContract).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private static readonly Lazy<IReadOnlyDictionary<string, string>> InstalledVersions = new(() =>
        InstalledServices().GetServices<Elsa.Activities.ActivityRegistration>()
            .GroupBy(registration => registration.Descriptor.Type, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last().Descriptor.Version, StringComparer.Ordinal));

    public static bool IsInstalled(string type) => InstalledVersions.Value.ContainsKey(type);

    /// <summary>The version an executable pins for <paramref name="type"/>. The tests' own activities are 1.0.0.</summary>
    public static string VersionOf(string type) => InstalledVersions.Value.GetValueOrDefault(type,
        type.StartsWith("Elsa.", StringComparison.Ordinal) ? BuiltInVersion : "1.0.0");

    // ---- nodes ---------------------------------------------------------------------------------------------------------

    public static ExecutableNode Node(string id, string type, RuntimeInputBinding[]? inputs = null, ExecutableActivityStructure? structure = null,
        ExecutableChildSlot[]? slots = null, RuntimeOutputCapture[]? captures = null, string descriptorType = Elsa.Activities.ActivityRegistry.CatalogConsumer,
        object? descriptor = null, string? displayName = null, IReadOnlyDictionary<string, string>? metadata = null, string? version = null)
    {
        version ??= VersionOf(type);
        structure = WithIterationValues(type, structure, inputs ?? []);
        metadata ??= displayName is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["displayName"] = displayName };
        if (type == Types.RunJavaScript && descriptor is null && descriptorType == Elsa.Activities.ActivityRegistry.CatalogConsumer)
            return ScriptNode(id, version, inputs ?? [], captures ?? [], metadata);

        if (descriptor is null && descriptorType == Elsa.Activities.ActivityRegistry.CatalogConsumer &&
            type is Types.WriteLine or Types.WriteLines or Types.Fault or Types.Break or Types.Inline)
            return PrimitiveNode(id, type, version, inputs ?? [], captures ?? [], metadata);

        return new(id, id, type, version, descriptorType, JsonSerializer.SerializeToElement(descriptor ?? new { }),
            (inputs ?? []).ToDictionary(input => input.InputKey, StringComparer.Ordinal),
            metadata, slots, structure, outputCaptures: (captures ?? []).ToDictionary(capture => capture.OutputName, StringComparer.Ordinal));
    }

    // The publish compiler pins the names a loop declares for its passes.
    private static ExecutableActivityStructure? WithIterationValues(string type, ExecutableActivityStructure? structure, RuntimeInputBinding[] inputs)
    {
        string[] names = type switch
        {
            Types.For => ["index"],
            Types.ForEach or "Elsa.ParallelForEach" => ["currentItem", "currentIndex"],
            _ => []
        };
        if (structure is null || names.Length == 0 || structure.Payload.TryGetProperty(ExecutableActivityStructure.PublishedIterationValuesProperty, out _))
            return structure;
        if (inputs.Any(input => input is { InputKey: "ExposeIndex", LiteralValue: { } value } &&
                bool.TryParse(value.ToString(), out var exposed) && !exposed)) names = ["currentItem"];
        var payload = System.Text.Json.Nodes.JsonObject.Create(structure.Payload)!;
        payload[ExecutableActivityStructure.PublishedIterationValuesProperty] = JsonSerializer.SerializeToNode(names);
        return new(structure.Kind, structure.SchemaVersion, JsonSerializer.SerializeToElement(payload));
    }

    private static ValueTypeDescriptor ResultType(Type type) =>
        ValueTypeDescriptor.FromTypeReference(TypeReferenceFactory.FromClrType(type, TypeAliasConvention.CanonicalAlias));

    private static ExecutableNode PrimitiveNode(string id, string type, string version, RuntimeInputBinding[] inputs,
        RuntimeOutputCapture[] captures, IReadOnlyDictionary<string, string> metadata)
    {
        var kind = Elsa.Activities.ActivityRegistry.CatalogConsumer;
        var payload = JsonSerializer.SerializeToElement(new { type = type });
        var result = new ActivityResultContract(type == Types.Inline ? new ValueTypeDescriptor("Object") : ResultType(typeof(Elsa.Activities.ActivityUnit)), false, ActivityValuePolicy.Default, []);
        string[] outcomes = type == Types.Break ? ["Break"] : ["Done"];
        var contract = new ActivityContract(type, version, kind, payload, [], result, outcomes,
            new ActivityActivationRequirement(kind, type), Elsa.Activities.SideEffectProfile.ReplaySafe);
        return new ExecutableNode(id, id, type, version,
            new RuntimeActivityDescriptor(Elsa.Activities.ActivityRegistry.CatalogConsumer, "1", payload),
            inputs.Select(input => Rekey(input, (type, input.InputKey) switch
            {
                (Types.WriteLine, "Text") => "text",
                (Types.Fault, "Code") => "code",
                (Types.Fault, "Message") => "message",
                (Types.Fault, "Category") => "category",
                (Types.Fault, "FaultType") => "faultType",
                _ => input.InputKey
            })).ToDictionary(input => input.InputKey, StringComparer.Ordinal),
            captures.ToDictionary(capture => capture.OutputName, StringComparer.Ordinal),
            metadata, activityContract: contract);
    }

    private static ExecutableNode ScriptNode(string id, string version, RuntimeInputBinding[] inputs,
        RuntimeOutputCapture[] captures, IReadOnlyDictionary<string, string> metadata)
    {
        const string key = Types.RunJavaScript;
        var kind = Elsa.Activities.ActivityRegistry.CatalogConsumer;
        var payload = JsonSerializer.SerializeToElement(new { type = key });
        var result = new ActivityResultContract(new ValueTypeDescriptor("Object"), false, ActivityValuePolicy.Default,
            [new("result", "value", new ValueTypeDescriptor("Object"), false, ActivityValuePolicy.Default)]);
        var outcomes = inputs.FirstOrDefault(input => input.InputKey.Equals("possibleOutcomes", StringComparison.OrdinalIgnoreCase))?.LiteralValue is
            { ValueKind: JsonValueKind.Array } declared
            ? declared.EnumerateArray().Select(value => value.GetString()!).Prepend("Done").ToArray()
            : ["Done"];
        var contract = new ActivityContract(key, version, kind, payload, [], result, outcomes, new ActivityActivationRequirement(kind, key));
        return new ExecutableNode(id, id, key, version,
            new RuntimeActivityDescriptor(Elsa.Activities.ActivityRegistry.CatalogConsumer, "1", payload),
            inputs.Select(input => Rekey(input, input.InputKey switch
            {
                "Script" => "script",
                "Arguments" => "arguments",
                "PossibleOutcomes" => "possibleOutcomes",
                _ => input.InputKey
            })).ToDictionary(input => input.InputKey, StringComparer.Ordinal),
            captures.ToDictionary(capture => capture.OutputName, StringComparer.Ordinal),
            metadata, activityContract: contract);
    }

    public static ExecutableNode Intrinsic(string id, WorkflowIntrinsicKind kind, RuntimeVariableReference? variable, params RuntimeInputBinding[] inputs) =>
        new(id, id, $"elsa.intrinsic.{kind.ToString().ToLowerInvariant()}", "1.0.0", WellKnownRuntimeActivityConsumers.Intrinsic,
            JsonSerializer.SerializeToElement(new { kind = kind.ToString(), schemaVersion = "1.0.0" }),
            inputs.ToDictionary(input => input.InputKey, StringComparer.Ordinal), new Dictionary<string, string>(),
            intrinsicKind: kind, intrinsicVariable: variable);

    public static ExecutableNode Set(string id, string variableKey, RuntimeInputBinding value) =>
        Intrinsic(id, WorkflowIntrinsicKind.Set, new RuntimeVariableReference(variableKey, WorkflowScope), Rekey(value, WorkflowIntrinsicInputKeys.Value));

    public static ExecutableNode SetOutput(string id, string name, RuntimeInputBinding value) =>
        Intrinsic(id, WorkflowIntrinsicKind.SetOutput, null, Literal(WorkflowIntrinsicInputKeys.Name, name, "String"), Rekey(value, WorkflowIntrinsicInputKeys.Value));

    /// <summary>A flowchart that starts at its first activity.</summary>
    public static ExecutableNode Flowchart(string id, ExecutableNode[] activities, params (string From, string Port, string To)[] connections) =>
        Node(id, Types.Flowchart, structure: Structure("elsa.flowchart.structure", new
        {
            startNodeId = activities[0].ExecutableNodeId,
            connections = connections.Select(connection => new { source = new { nodeId = connection.From, port = connection.Port }, target = new { nodeId = connection.To } }).ToArray()
        }), slots: [Slot("Flowchart.Activities", activities)]);

    public static ExecutableNode Sequence(string id, params ExecutableNode[] children) =>
        Node(id, Types.Sequence, structure: Structure("elsa.sequence.structure", new { activities = children.Select(c => c.ExecutableNodeId) }),
            slots: [Slot("Sequence.Activities", children)]);

    public static ExecutableNode WriteLine(string id, RuntimeInputBinding text) => Node(id, Types.WriteLine, [Rekey(text, "text")]);

    public static ExecutableActivityStructure Structure(string kind, object payload, string version = "1.0.0") =>
        new(kind, version, JsonSerializer.SerializeToElement(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

    public static ExecutableChildSlot Slot(string name, params ExecutableNode[] children) => new(name, children);

    public static RuntimeOutputCapture Capture(string output, string variableName, ValueConversionPlan? plan = null) =>
        new(output, $"variable:{variableName}", new RuntimeValueTypeDescriptor("Object", null, null), DurableValueLifecycle.Instance, DurableValueStorage.Inline, true,
            conversionPlan: plan);

    /// <summary>A capture into a variable of the reusable activity the node is in, by the variable's reference key.</summary>
    public static RuntimeOutputCapture BodyCapture(string output, string variableKey) =>
        new(output, $"graph-variable:{variableKey}", new RuntimeValueTypeDescriptor("Object", null, null), DurableValueLifecycle.Instance, DurableValueStorage.Inline, true);

    // ---- bindings ------------------------------------------------------------------------------------------------------

    public static RuntimeInputBinding Literal(string input, object? value, string alias = "Object", ValueConversionPlan? plan = null) =>
        new(input, new ValueTypeDescriptor(alias), SavedInline, RuntimeInputBindingSource.Literal,
            literal: value is null ? ValueEnvelope.Null(new ValueTypeDescriptor(alias), SavedInline) : ValueEnvelope.Inline(new ValueTypeDescriptor(alias), JsonSerializer.SerializeToElement(value), SavedInline),
            conversionPlan: plan);

    public static RuntimeInputBinding VariableRead(string input, string variableKey, string scope = WorkflowScope, ValueProtectionPolicy? policy = null,
        ValueConversionPlan? plan = null) =>
        new(input, new ValueTypeDescriptor("Object"), policy ?? SavedInline, RuntimeInputBindingSource.VariableRead,
            variable: new RuntimeVariableReference(variableKey, scope), conversionPlan: plan);

    public static RuntimeInputBinding VariableMember(string input, string variableKey, params string[] segments) =>
        new(input, new ValueTypeDescriptor("Object"), SavedInline, RuntimeInputBindingSource.VariableMember, Selection(segments),
            variable: new RuntimeVariableReference(variableKey, WorkflowScope));

    /// <summary>A member read of a variable that the container <paramref name="scope"/> declares.</summary>
    public static RuntimeInputBinding ScopedVariableMember(string input, string variableKey, string scope, params string[] segments) =>
        new(input, new ValueTypeDescriptor("Object"), SavedInline, RuntimeInputBindingSource.VariableMember, Selection(segments),
            variable: new RuntimeVariableReference(variableKey, scope));

    public static RuntimeInputBinding Request(string input, string member, ValueConversionPlan? plan = null) =>
        new(input, new ValueTypeDescriptor("Object"), SavedInline, RuntimeInputBindingSource.WorkflowRequest, workflowRequest: new RuntimeWorkflowRequestReference(member),
            conversionPlan: plan);

    public static RuntimeInputBinding RequestMember(string input, string member, params string[] segments) =>
        new(input, new ValueTypeDescriptor("Object"), SavedInline, RuntimeInputBindingSource.WorkflowRequestMember, Selection(segments),
            workflowRequest: new RuntimeWorkflowRequestReference(member));

    public static RuntimeInputBinding Result(string input, string producer, string projection, ValueConversionPlan? plan = null) =>
        new(input, new ValueTypeDescriptor("Object"), SavedInline, RuntimeInputBindingSource.ActivityResult,
            activityResult: new RuntimeActivityResultReference(producer, projection, null), conversionPlan: plan);

    public static RuntimeInputBinding ResultMember(string input, string producer, string projection, params string[] segments) =>
        new(input, new ValueTypeDescriptor("Object"), SavedInline, RuntimeInputBindingSource.ActivityResultMember, Selection(segments),
            activityResult: new RuntimeActivityResultReference(producer, projection, null));

    public static RuntimeInputBinding Expression(string input, string language, string text, string alias,
        IReadOnlyDictionary<string, ExpressionParameterBinding>? parameters = null, IReadOnlyDictionary<string, ValueConversionPlan>? plans = null,
        object? options = null, VariableReadFallback? fallback = null, ValueConversionPlan? plan = null) =>
        new(input, new ValueTypeDescriptor(alias), SavedInline, RuntimeInputBindingSource.Expression,
            expression: new RuntimeExpressionBinding(language, text, parameters: parameters, parameterConversionPlans: plans,
                options: options is null ? null : JsonSerializer.SerializeToElement(options), variableReadFallback: fallback), conversionPlan: plan);

    public static RuntimeInputBinding Secret(string input, string name) =>
        new(input, new ValueTypeDescriptor("String"), SavedInline, RuntimeInputBindingSource.SecretRead, secret: new RuntimeSecretReference(name));

    public static RuntimeInputBinding Rekey(RuntimeInputBinding binding, string input) =>
        new(input, binding.TargetType, binding.EffectivePolicy, binding.Source, binding.Selection, binding.Literal, binding.WorkflowRequest,
            binding.Variable, binding.ActivityResult, binding.Expression, binding.Metadata, binding.ConversionPlan, binding.ConversionRequest, binding.Secret);

    /// <summary>The plan publication pins for a Double bound to a String (Studio's "Double → String · automatic").</summary>
    public static ValueConversionPlan NumericToString() =>
        Plan("Double", "String", ValueConversionOperation.NumericToString);

    /// <summary>A plan as publication pins it: an operation, or a profile under the Profile operation.</summary>
    public static ValueConversionPlan Plan(string source, string target, ValueConversionOperation operation,
        ValueRepresentation representation = ValueRepresentation.TypedValue, string? profile = null, ValueConversionLimits? limits = null,
        CollectionKind sourceKind = CollectionKind.Single, CollectionKind targetKind = CollectionKind.Single) =>
        new(ValueConversionPlan.CurrentSchemaVersion, representation, new ValueTypeDescriptor(source, sourceKind), new ValueTypeDescriptor(target, targetKind),
            ValueConversionMode.Auto, operation, profile is null ? null : new ValueConversionProfileReference(profile, "1"), limits, null);

    /// <summary>The plan publication pins for a JSON value, such as a script result, read into <paramref name="target"/>.</summary>
    public static ValueConversionPlan JsonPlan(string target, string source = "Any") =>
        Plan(source, target, ValueConversionOperation.Profile, ValueRepresentation.StructuredValue, "elsa.json");

    /// <summary>The plan publication pins for formatted content, such as a response body, captured as JSON into <paramref name="target"/>.</summary>
    public static ValueConversionPlan JsonText(string target = "Object") =>
        new(ValueConversionPlan.CurrentSchemaVersion, ValueRepresentation.FormattedContent, new ValueTypeDescriptor("String"), new ValueTypeDescriptor(target),
            ValueConversionMode.Auto, ValueConversionOperation.Profile, new ValueConversionProfileReference("elsa.json", "1"), null, null);

    public static ValueConversionPlan NumericWidening() =>
        new(ValueConversionPlan.CurrentSchemaVersion, ValueRepresentation.TypedValue, new ValueTypeDescriptor("Int32"), new ValueTypeDescriptor("Int64"),
            ValueConversionMode.Auto, ValueConversionOperation.NumericWidening, null, null, null);

    public static RuntimeReadSelection Selection(string[] segments) => new(RuntimeReadSelection.CurrentSchemaVersion, segments, RuntimeReadSelectionMode.DeferredFit);
}
