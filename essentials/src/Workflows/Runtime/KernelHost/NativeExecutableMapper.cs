extern alias PublicationValues;

using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Services;
using Native = Kernel.Native;
using RegisteredDescriptor = Elsa.Activities.ActivityDescriptor;
using Registration = Elsa.Activities.ActivityRegistration;
using RuntimeVariableDeclarationProjector = PublicationValues::Elsa.Workflows.Runtime.Services.Values.RuntimeVariableDeclarationProjector;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>
/// Maps a compiled <see cref="WorkflowExecutable"/>, as publishing stores it, to the Native workflow a kernel host runs. The
/// workflow's id is the executable's artifact id and its definition is the executable's definition id, so instance reads
/// and schedules key on the definition and an instance runs the artifact it started on. Anything this host does not run
/// is refused with a <see cref="NativeMappingRefusedException"/> that names the node, before anything is minted or served.
/// The rules are those of <c>docs/architecture/definitions-on-the-kernel.md</c>, "Mapping rules".
/// </summary>
public static partial class NativeExecutableMapper
{
    private static readonly ConditionalWeakTable<Registration, IPrototypeExecutableShape> PrototypeRegistrations = new();

    // Non-packable kernel fixtures can select a prototype shape through their registry without a legacy CLR declaration.
    internal static Registration RegisterPrototype(Registration registration, IPrototypeExecutableShape shape)
    {
        PrototypeRegistrations.Add(registration, shape);
        return registration;
    }

    internal static IPrototypeExecutableShape? FindPrototype(Registration registration) =>
        PrototypeRegistrations.TryGetValue(registration, out var shape) ? shape : null;

    private static bool UnsupportedOutputPolicy(ValueProtectionPolicy policy) =>
        policy.HidesValue() || policy.RedactionMode is not null || policy.RetentionPolicy is not null ||
        policy.Storage is DurableValueStorage.External or DurableValueStorage.Custom;

    internal static bool RequiresProtectedValue(RuntimeInputBinding binding) =>
        UnsupportedOutputPolicy(binding.EffectivePolicy) ||
        binding.Literal is { } literal && UnsupportedOutputPolicy(literal.Policy);

    /// <summary>
    /// Reopens an artifact that uses only kernel intrinsics and graph boundaries, or returns null when the store has no match.
    /// A host with activities supplies its registry when it reopens an artifact.
    /// </summary>
    /// <exception cref="NativeMappingRefusedException">The artifact holds an activity or a binding this host does not run.</exception>
    public static async ValueTask<Native.Workflow?> MapStoredAsync(IWorkflowExecutableStore executables, string artifactId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(executables);
        return await executables.FindAsync(artifactId, cancellationToken) is { } executable ? Map(executable) : null;
    }

    /// <summary>Reopens a compiled artifact using the host's installed activity registrations.</summary>
    public static async ValueTask<Native.Workflow?> MapStoredAsync(IWorkflowExecutableStore executables,
        Elsa.Activities.IActivityRegistry activityRegistry, string artifactId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(executables);
        ArgumentNullException.ThrowIfNull(activityRegistry);
        return await executables.FindAsync(artifactId, cancellationToken) is { } executable
            ? Map(executable, KernelHostCapabilities.All, definition: null, activityRegistry: activityRegistry)
            : null;
    }

    /// <summary>The Native workflow for <paramref name="executable"/>, or a refusal naming the node (and input) it cannot map.</summary>
    /// <exception cref="NativeMappingRefusedException">The executable holds an activity or a binding this host does not run.</exception>
    public static Native.Workflow Map(WorkflowExecutable executable) => Map(executable, KernelHostCapabilities.All);

    /// <summary>
    /// Maps the kernel intrinsics and graph boundaries of <paramref name="executable"/> on a foundation with
    /// <paramref name="capabilities"/>. Activities require the host's registry.
    /// </summary>
    /// <exception cref="NativeMappingRefusedException">The executable holds an activity or a binding this host does not run.</exception>
    public static Native.Workflow Map(WorkflowExecutable executable, KernelHostCapabilities capabilities) =>
        Map(executable, capabilities, definition: null);

    /// <summary>The name the run's state keeps a workflow variable under: its declared name, or that name with a prefix when Native uses it itself (#6797).</summary>
    internal static string NativeVariableName(string declaredName) => Mapping.NativeName(declaredName);

    internal static WorkflowExecutableIdentity? ReadMaterialSelection(string? token, string artifactId)
    {
        if (string.IsNullOrEmpty(token)) return null;
        try
        {
            return JsonSerializer.Deserialize<WorkflowExecutableIdentity>(token) is { } identity && identity.ArtifactId == artifactId &&
                !string.IsNullOrWhiteSpace(identity.DefinitionId) && !string.IsNullOrWhiteSpace(identity.DefinitionVersionId) &&
                !string.IsNullOrWhiteSpace(identity.ArtifactHash) && !string.IsNullOrWhiteSpace(identity.ArtifactVersion) &&
                token == JsonSerializer.Serialize(identity) ? identity : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Maps canonical material under the logical definition of its selected publication.</summary>
    internal static Native.Workflow Map(WorkflowExecutable executable, KernelHostCapabilities capabilities, string? definition,
        bool requireTestRunChildren = false, Elsa.Activities.IActivityRegistry? activityRegistry = null) =>
        MapCore(executable, capabilities, definition, requireTestRunChildren, activityRegistry);

    // Test Runs and actor reconstruction keep the installed registrations and apply only the run's capability selection.
    internal static Native.Workflow MapForRun(WorkflowExecutable executable, KernelHostCapabilities capabilities, string? definition,
        Elsa.Activities.IActivityRegistry? activityRegistry, bool requireTestRunChildren = false) =>
        MapCore(executable, capabilities, definition, requireTestRunChildren, activityRegistry, registrationCapabilities: capabilities);

    // Only the standalone simulator supplies test activities and validation.
    internal static Native.Workflow MapPrototype(WorkflowExecutable executable, Func<string, Type?> prototypeActivities, Func<Type, IPrototypeExecutableShape?> prototypeShapes,
        KernelHostCapabilities? capabilities = null, Func<string, string?>? prototypeRefusal = null) =>
        MapCore(executable, capabilities ?? KernelHostCapabilities.All, null, false, null, prototypeActivities, prototypeShapes, prototypeRefusal);

    private static Native.Workflow MapCore(WorkflowExecutable executable, KernelHostCapabilities capabilities, string? definition,
        bool requireTestRunChildren, Elsa.Activities.IActivityRegistry? activityRegistry,
        Func<string, Type?>? prototypeActivities = null, Func<Type, IPrototypeExecutableShape?>? prototypeShapes = null,
        Func<string, string?>? prototypeRefusal = null, KernelHostCapabilities? registrationCapabilities = null)
    {
        ArgumentNullException.ThrowIfNull(executable);
        ArgumentNullException.ThrowIfNull(capabilities);
        try
        {
            RequireStorageDrivers(executable, capabilities);
            if (activityRegistry is not null && InstalledActivityTestRefusal(executable, activityRegistry) is { } unavailable)
                return RefusedInstalledActivityTest(executable, definition, unavailable);

            var registrations = activityRegistry is null ? null : ResolveRegistrations(executable, activityRegistry, registrationCapabilities);
            var mapping = new Mapping(executable, capabilities, requireTestRunChildren, registrations,
                activityRegistry as KernelActivityRegistry, prototypeActivities, prototypeShapes);
            var root = mapping.MapNode(executable.RootActivity, Scope.Workflow);
            var variables = mapping.WorkflowVariables();
            Native.Workflow workflow;
            try
            {
                workflow = new Native.Workflow(executable.Identity.ArtifactId, root, variables, definition ?? executable.Identity.DefinitionId)
                {
                    ExecutableSelection = JsonSerializer.Serialize(executable.Identity),
                    UndefinedAsNull = executable.ValuePolicies.UndefinedAsNull,
                    VariableLabels = mapping.VariableLabels(),
                    VariableStorage = mapping.VariableStorage(),
                    StoredInputs = mapping.StoredInputs(),
                    OutputStorage = (executable.OutputStorageDrivers ?? ReadOnlyDictionary<string, string>.Empty)
                        .ToDictionary(output => output.Key, output => Mapping.StorageOf(output.Value)!, StringComparer.Ordinal),
                    CapturedVariable = mapping.CapturedVariable(),
                    DefaultOnNull = executable.ValuePolicies.DefaultOnNull,
                    IncidentStrategy = IncidentStrategyOf(executable, executable.RootActivity.ExecutableNodeId),
                    ReturnRootResult = IsActivityTest(executable),
                    RootOutputPaths = IsActivityTest(executable) && root.Type != typeof(Native.GraphActivity) ? OutputPaths(executable.RootActivity) : null
                };
            }
            catch (Native.NativeDefinitionException invalid)
            {
                // The Native definition's own rules (unique Switch labels, a GraphActivity's single body and declarations, a
                // Complete inside a boundary, a Set Output it declares), which name the node that breaks one.
                var message = invalid.Message.Replace($" in '{executable.Identity.ArtifactId}'", "", StringComparison.Ordinal);
                throw NativeMappingRefusedException.Activity(invalid.Node, $"{message} Change the node so that it follows this rule.");
            }
            if (prototypeRefusal is not null || mapping.HasPrototypeShapes)
                foreach (var node in workflow.Nodes.Values.OrderBy(node => node.Id, StringComparer.Ordinal))
                {
                    var reason = node.Hosted is { PinnedVersion: null } hosted ? prototypeRefusal?.Invoke(hosted.Activity) : null;
                    if ((reason ?? mapping.RefuseFixture(capabilities, workflow, node)) is { } refusal)
                        throw NativeMappingRefusedException.Activity(node.Id, refusal);
                }
            return workflow;
        }
        catch (NativeMappingRefusedException refused) when (refused.DisplayName is null &&
            executable.NodesById.GetValueOrDefault(refused.Node)?.Metadata.GetValueOrDefault(DisplayNameMetadataKey) is { Length: > 0 } name)
        {
            throw refused.Named(name);
        }
    }

    private static void RequireStorageDrivers(WorkflowExecutable executable, KernelHostCapabilities capabilities)
    {
        var missing = executable.StorageDriverRequirements.Select(requirement => requirement.DriverKey).FirstOrDefault(driver =>
            driver is not (WellKnownRuntimeDurableValueStorageDrivers.Json or WellKnownRuntimeDurableValueStorageDrivers.Memory) &&
            !capabilities.StorageDrivers.Contains(driver));
        if (missing is not null)
            throw NativeMappingRefusedException.Registration(executable.RootActivity.ExecutableNodeId,
                $"This host has no storage driver '{missing}', which the workflow stores values with. Register one under that key, or republish the workflow with another.");
    }

    private static string? RefusalForRun(Registration registration, KernelHostCapabilities capabilities)
    {
        if (LegacyActivitySource.BridgeFor(registration) is { } bridge)
            return bridge.RunAvailability is { } availability ? availability(capabilities) : registration.Unavailable;

        return registration.UnavailableFor(new(capabilities.Schedules, capabilities.Timers,
            capabilities.Children, capabilities.RequestEndpoints));
    }

    private static Dictionary<string, Registration> ResolveRegistrations(WorkflowExecutable executable,
        Elsa.Activities.IActivityRegistry activityRegistry, KernelHostCapabilities? capabilities)
    {
        var registry = new Elsa.Activities.ActivityRegistry(activityRegistry.All);
        var selections = new Dictionary<string, Registration>(StringComparer.Ordinal);
        foreach (var node in executable.Nodes.OrderBy(node => node.ExecutableNodeId, StringComparer.Ordinal))
        {
            if (node.IntrinsicKind is not null || node.DescriptorType == WellKnownRuntimeActivityConsumers.GraphActivity)
                continue;

            var registration = registry.Find(node.ActivityType, node.ActivityTypeVersion);
            if (registration is null)
                throw NativeMappingRefusedException.Registration(node.ExecutableNodeId,
                    $"Install a compatible registration for {node.ActivityType} at pinned version {node.ActivityTypeVersion}, or republish the workflow from source.");
            var refusal = capabilities is null ? registration.Unavailable : RefusalForRun(registration, capabilities);
            if (refusal is { } reason)
                throw NativeMappingRefusedException.Registration(node.ExecutableNodeId, reason);
            // A registered worker pins its declaration in the catalog payload, even when the authored placement is Inline.
            if (node.DescriptorType == Elsa.Activities.ActivityRegistry.CatalogConsumer &&
                registration.Descriptor is not { Kind: Elsa.Activities.ActivityKind.Leaf, Background: not null } &&
                node.DescriptorPayload.ValueKind == JsonValueKind.Object &&
                node.DescriptorPayload.TryGetProperty("background", out var background) && background.ValueKind == JsonValueKind.Object)
                throw NativeMappingRefusedException.Registration(node.ExecutableNodeId,
                    $"{registration.Descriptor.Type} {registration.Descriptor.Version} does not preserve pinned background placement. " +
                    "Install a compatible version that declares [Background], or republish the workflow from source.");
            if (Elsa.Primitives.Versioning.SemVer.TryParse(node.ActivityTypeVersion, out var pinned) &&
                Elsa.Primitives.Versioning.SemVer.TryParse(registration.Descriptor.Version, out var installed) && installed > pinned)
                RequireCompatibleDescriptor(node, registration);
            selections.Add(node.ExecutableNodeId, registration);
        }
        return selections;
    }

    private static bool SupportsStructure(Registration registration, ExecutableActivityStructure structure) =>
        registration.Descriptor.Structure is { } current && current.Kind == structure.Kind &&
        (current.SchemaVersion == structure.SchemaVersion ||
            ReadCompositeCompatibility(registration)?.ReadsVersion(structure.SchemaVersion) == true);

    internal static CompositeCompatibility? ReadCompositeCompatibility(Registration registration) =>
        CompositeCompatibility.ForRegistration(registration);

    private static void RequireCompatibleDescriptor(ExecutableNode node, Registration registration)
    {
        var descriptor = registration.Descriptor;
        var inputs = descriptor.Inputs.ToDictionary(input => input.Key, StringComparer.Ordinal);
        if (node.InputBindings.Keys.FirstOrDefault(key => !inputs.ContainsKey(key) &&
                node.ActivityContract?.Inputs.GetValueOrDefault(key)?.IsStructureInput != true) is { } unknownInput)
            throw Refused($"input '{unknownInput}'");
        var contract = node.ActivityContract;
        var pinned = contract is null ? ReadResultlessRegisteredDescriptor(node) : null;
        if ((contract?.SideEffectProfile == SideEffectProfile.ReplaySafe || pinned?.SideEffects == Elsa.Activities.SideEffectProfile.ReplaySafe) &&
            descriptor.SideEffects != Elsa.Activities.SideEffectProfile.ReplaySafe)
            throw Refused("replay-safe guarantee");

        if (contract is not null)
        {
            foreach (var input in contract.Inputs.Values.Where(input => !input.IsStructureInput))
                RequireInput(input.Key, input.Type.Alias, input.Type.CollectionKind.ToString(), input.IsNullable,
                    input.IsRequired, input.IsCredential, input.ConnectionType);
            RequireNoNewRequiredInput(contract.Inputs.ContainsKey);

            if (descriptor.Result is { } result
                    ? !SameType(contract.Result.Type, result.Type, result.CollectionKind)
                    : contract.Result.IsRequired)
                throw Refused("result type");
            var outputs = descriptor.Outputs.ToDictionary(output => output.Key, StringComparer.Ordinal);
            foreach (var output in contract.Result.Projections.Values)
                if (!outputs.TryGetValue(output.Key, out var current) || !SameType(output.Type, current.Type, current.CollectionKind) ||
                    (current.Path ?? "$") != output.Path || output.IsRequired && !current.IsRequired)
                    throw Refused($"output '{output.Key}'");
        }
        else if (pinned is not null)
        {
            foreach (var input in pinned.Inputs)
                RequireInput(input.Key, input.Type, input.CollectionKind, input.IsNullable,
                    input.Required, input.IsCredential, input.ConnectionType);
            RequireNoNewRequiredInput(key => pinned.Inputs.Any(input => input.Key == key));
        }
        if (contract is not null || pinned is not null)
        {
            try
            {
                var outcomes = ResolveOutcomes(node, registration);
                var pinnedOutcomes = contract?.Outcomes ?? ProjectOutcomes(node, pinned!, hasDeclaredValueOutcomes: true);
                if (pinnedOutcomes.FirstOrDefault(outcome => !outcomes.Contains(outcome)) is { } missingOutcome)
                    throw Refused($"outcome '{missingOutcome}'");
            }
            catch (ArgumentException error)
            {
                throw NativeMappingRefusedException.Registration(node.ExecutableNodeId,
                    $"{descriptor.Type} {descriptor.Version} cannot use this pinned outcome binding. {error.Message}");
            }
        }
        if (node.Structure is { } structure && !SupportsStructure(registration, structure))
            throw Refused($"structure '{structure.Kind}' at schema {structure.SchemaVersion}");
        if (node.ChildSlots.FirstOrDefault(slot => !descriptor.Slots.Any(current => current.Key == slot.Name ||
                    current.SlotNameTemplate is not null && slot.Name.StartsWith(current.Key, StringComparison.Ordinal))) is { } missingSlot)
            throw Refused($"child slot '{missingSlot.Name}'");

        void RequireInput(string key, string alias, string? shape, bool nullable, bool required, bool credential, string? connectionType)
        {
            if (!inputs.TryGetValue(key, out var current) || TypeAliasConvention.ReadAlias(alias) != TypeAliasConvention.ReadAlias(current.Type) ||
                !string.Equals(shape ?? nameof(CollectionKind.Single), current.CollectionKind ?? nameof(CollectionKind.Single), StringComparison.OrdinalIgnoreCase) ||
                nullable && !current.IsNullable || !required && current.Required ||
                credential != current.IsCredential || connectionType != current.ConnectionType)
                throw Refused($"input '{key}'");
        }

        void RequireNoNewRequiredInput(Func<string, bool> wasDeclared)
        {
            if (inputs.Values.FirstOrDefault(input => input.Required && !wasDeclared(input.Key)) is { } newRequired)
                throw Refused($"input contract, because it adds required input '{newRequired.Key}'");
        }

        NativeMappingRefusedException Refused(string member) => NativeMappingRefusedException.Registration(node.ExecutableNodeId,
            $"{descriptor.Type} {descriptor.Version} does not preserve pinned {member}. Install a compatible version or republish the workflow from source.");

        static bool SameType(ValueTypeDescriptor old, string alias, string? shape) =>
            old.Alias == TypeAliasConvention.ReadAlias(alias) && (shape is null
            ? old.CollectionKind == CollectionKind.Single
            : string.Equals(old.CollectionKind.ToString(), shape, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly JsonSerializerOptions RegisteredDescriptorOptions = new(JsonBaseline.Options)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static RegisteredDescriptor? ReadResultlessRegisteredDescriptor(ExecutableNode node)
    {
        // The compiler retains the registry descriptor even when it has no typed result contract.
        if (node.DescriptorType != Elsa.Activities.ActivityRegistry.CatalogConsumer)
            return null;

        if (node.DescriptorSchemaVersion == RuntimeActivityDescriptor.InitialSchemaVersion &&
            node.DescriptorPayload.ValueKind == JsonValueKind.Object)
        {
            try
            {
                if (node.DescriptorPayload.Deserialize<RegisteredDescriptor>(RegisteredDescriptorOptions) is
                    { Result: null, Inputs: not null, Outputs.Count: 0, Outcomes: not null } pinned &&
                    pinned.Type == node.ActivityType && pinned.Version == node.ActivityTypeVersion)
                    return pinned;
            }
            catch (JsonException)
            {
                // Refuse unreadable descriptor metadata without disclosing its contents.
            }
        }

        throw NativeMappingRefusedException.Registration(node.ExecutableNodeId,
            $"Cannot read the pinned registered descriptor for {node.ActivityType} {node.ActivityTypeVersion}. Republish the workflow from source.");
    }

    private static HashSet<string> ResolveOutcomes(ExecutableNode node, Registration registration) =>
        ProjectOutcomes(node, registration.Descriptor, node.DescriptorType == Elsa.Activities.ActivityRegistry.CatalogConsumer ||
            LegacyActivitySource.BridgeFor(registration)?.Declaration is not null || UsesClrAuthoredAdapter(registration));

    // A module may retain its authored CLR activity and bind a separate, exact invocation class.
    // These registrations still serve the same CLR publications and use their pinned leaf shape.
    private static bool UsesClrAuthoredAdapter(Registration registration) => registration is
        {
            FactoryBindsDeclaredImplementation: true,
            ImplementationType: { IsClass: true, IsAbstract: false } declaration,
            BindingImplementationType: not null,
            Descriptor.Kind: Elsa.Activities.ActivityKind.Leaf
        } &&
        typeof(Elsa.Activities.Runtime.Core.Contracts.IActivity).IsAssignableFrom(declaration) &&
        !typeof(Elsa.Activities.IActivityImplementation).IsAssignableFrom(declaration);

    private static HashSet<string> ProjectOutcomes(ExecutableNode node, Elsa.Activities.ActivityDescriptor descriptor,
        bool hasDeclaredValueOutcomes)
    {
        var outcomes = descriptor.Outcomes.ToHashSet(StringComparer.Ordinal);
        outcomes.UnionWith(ActivityOutcomeProjection.ForStructure(node.Structure));
        if (descriptor.ValueOutcomes is { } values)
        {
            // Catalog descriptors and CLR declarations carry both choices explicitly. Older descriptor-only CLR nodes can leave them unspecified.
            var unmatched = hasDeclaredValueOutcomes ? values.UnmatchedOutcome : values.UnmatchedOutcome ?? "Unmatched";
            bool? selects = hasDeclaredValueOutcomes || values.SelectsOnEveryCompletion ? values.SelectsOnEveryCompletion : null;
            ActivityOutcomeProjection.AddLiteralOutcomes(outcomes, node.InputBindings, values.InputKey, unmatched, selects);
        }
        if (outcomes.Count == 0)
            outcomes.Add("Done");
        return outcomes;
    }

    /// <summary>
    /// The incident strategy the publication pinned (#6727): the two built-ins run; any other is refused at publication,
    /// located on the root, since this host has no way to run it.
    /// </summary>
    private static Native.IncidentStrategy IncidentStrategyOf(WorkflowExecutable executable, string root) => executable.IncidentStrategy switch
    {
        var strategy when strategy.Equals(IncidentStrategyBuiltIns.FaultReference) => Native.IncidentStrategy.Fault,
        var strategy when strategy.Equals(IncidentStrategyBuiltIns.ContinueWithIncidentsReference) => Native.IncidentStrategy.ContinueWithIncidents,
        var strategy => throw NativeMappingRefusedException.Activity(root,
            $"Incident strategy '{strategy.Alias}' version {strategy.Version} does not run on this host, which runs Fault and ContinueWithIncidents (version 1). Choose one of them."),
    };

    /// <summary>The node metadata a display name is carried under, where the compiled node has one.</summary>
    private const string DisplayNameMetadataKey = "displayName";

    /// <summary>
    /// Where a node is mapped: in the workflow, or inside a GraphActivity's body, which sees only its boundary; and inside
    /// which loops, innermost first, whose iteration variables it sees.
    /// </summary>
    private sealed record Scope(GraphScope? Graph, IReadOnlyList<(string Node, Type Type)> Loops)
    {
        public static readonly Scope Workflow = new(null, []);

        public IReadOnlyList<ContainerScope> Containers { get; init; } = [];
        public IReadOnlyList<string> ScopeOrder { get; init; } = [];

        public Scope InLoop(string node, Type type) => this with
        {
            Loops = [(node, type), .. Loops],
            ScopeOrder = [node, .. ScopeOrder]
        };

        public Scope InContainer(ContainerScope container) => this with
        {
            Containers = [container, .. Containers],
            ScopeOrder = [container.Node, .. ScopeOrder]
        };
    }

    private sealed record ContainerScope(string Node, IReadOnlyDictionary<string, RuntimeVariableDeclaration> Variables);

    /// <summary>
    /// A GraphActivity's body sees only its boundary's inputs and variables. Inside it, a request read names a boundary
    /// input by its reference key (the Native input's name), and a workflow-scope variable read names a boundary variable.
    /// </summary>
    private sealed record GraphScope(string Node, IReadOnlySet<string> Inputs, IReadOnlyDictionary<string, string> Variables,
        IReadOnlyDictionary<string, Native.NativeValueStorage?> VariableStorage);

    private sealed partial class Mapping(WorkflowExecutable executable, KernelHostCapabilities capabilities, bool requireTestRunChildren,
        IReadOnlyDictionary<string, Registration>? registrations, KernelActivityRegistry? kernelRegistry,
        Func<string, Type?>? prototypeActivities, Func<Type, IPrototypeExecutableShape?>? prototypeShapes)
    {
        private const string WorkflowScopeId = VariableReference.WorkflowScopeId;
        private const string LegacyGraphScopeId = "activity-graph";
        private const string WorkflowVariableValueIdPrefix = RuntimeOutputCapture.WorkflowVariableValueIdPrefix;
        private const string GraphVariableValueIdPrefix = "graph-variable:";
        private const string WholeResult = "$result";
        private const string InputVariable = "input";
        private const string OutputVariable = "output";

        private IPrototypeExecutableShape? PrototypeShape(Type type, string node) =>
            registrations?.GetValueOrDefault(node) is { } registration ? FindPrototype(registration) : prototypeShapes?.Invoke(type);

        public bool HasPrototypeShapes { get; private set; }

        public string? RefuseFixture(KernelHostCapabilities capabilities, Native.Workflow workflow, Native.Node node) =>
            PrototypeShape(node.Type, node.Id)?.Refuse(capabilities, workflow, node);

        // Names Native uses itself: the run's input, the workflow's outputs (Set Output), and the loops' iteration
        // variables, which a loop body's scope declares.
        private static readonly string[] ReservedNames = [InputVariable, OutputVariable, "currentItem", "currentIndex", "index"];

        // What a workflow variable of such a name is kept under (#6797).
        private const string OwnNamePrefix = "@";

        /// <summary>
        /// The Native name of a workflow variable. Native reads a variable by its name, innermost scope first, and keeps
        /// the run's input, the workflow's outputs and its loops' iteration values under names of its own. A workflow
        /// variable an author gave one of those names is kept under that name with a prefix, so each read, Set, capture
        /// and script read reaches the variable publication bound it to, by key and declaring scope. A name that starts
        /// with the prefix gets it too, so no two variables ever share a Native name.
        /// </summary>
        internal static string NativeName(string name) =>
            ReservedNames.Contains(name, StringComparer.Ordinal) || name.StartsWith(OwnNamePrefix, StringComparison.Ordinal) ? OwnNamePrefix + name : name;

        private static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.Web);

        private readonly Dictionary<string, RuntimeVariableDeclaration> _variables =
            executable.WorkflowVariables.ToDictionary(variable => variable.VariableKey, StringComparer.Ordinal);

        // Every node's Native type, resolved up front so a result read can find its producer's shape wherever it sits, and
        // so the first node in document order that the kernel does not run is the one refused.
        private readonly Dictionary<string, Type> _types = executable.Nodes.ToDictionary(node => node.ExecutableNodeId, node => TypeOf(node, registrations, prototypeActivities), StringComparer.Ordinal);
        private readonly ILookup<string, WorkflowExecutableDependency> _testRunChildren = executable.Dependencies
            .SelectMany(dependency => dependency.DispatchNodeIds.Select(id => (Id: id, Dependency: dependency)))
            .ToLookup(edge => edge.Id, edge => edge.Dependency, StringComparer.Ordinal);

        private readonly Dictionary<string, string> _mappedContainerLabels = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PublishedIterationValues> _registeredIterations = new(StringComparer.Ordinal);

        private sealed record PublishedIterationValues(IReadOnlyList<string> Names, IReadOnlySet<string> Hidden);

        /// <summary>Author-facing names for variables whose engine names encode their scope.</summary>
        public IReadOnlyDictionary<string, string> VariableLabels() => executable.WorkflowVariables
            .Where(declaration => NativeName(declaration.Name) != declaration.Name)
            .Select(declaration => new KeyValuePair<string, string>(NativeName(declaration.Name), declaration.Name))
            .Concat(_mappedContainerLabels)
            .DistinctBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

        public Native.NativeCapturedVariable? CapturedVariable()
        {
            var selected = executable.WorkflowVariables.Where(variable => variable.CaptureAssignments).ToArray();
            if (selected.Length == 0) return null;
            if (selected is not [var variable] || variable.Policy.HidesValue())
                throw NativeMappingRefusedException.Activity(executable.RootActivity.ExecutableNodeId,
                    "Assignment capture requires one ordinary workflow-root variable.");
            return new(variable.VariableKey, NativeName(variable.Name), variable.Type.CollectionKind == CollectionKind.Single);
        }

        public IReadOnlyDictionary<string, JsonNode?> WorkflowVariables()
        {
            var root = executable.RootActivity.ExecutableNodeId;
            var variables = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
            foreach (var declaration in executable.WorkflowVariables)
            {
                var name = NativeName(declaration.Name);
                if (!variables.TryAdd(name, null))
                    throw NativeMappingRefusedException.Binding(root, declaration.Name, $"Two workflow variables are named '{declaration.Name}', and this host names variables. Rename one of them.");
                variables[name] = InitialValue(declaration, root, Scope.Workflow);
            }
            return variables;
        }

        public IReadOnlyDictionary<string, Native.NativeValueStorage> VariableStorage() => executable.WorkflowVariables
            .Select(declaration => (Name: NativeName(declaration.Name), Storage: StorageOf(declaration.StorageDriverKey)))
            .Where(variable => variable.Storage is not null)
            .ToDictionary(variable => variable.Name, variable => variable.Storage!, StringComparer.Ordinal);

        public IReadOnlyDictionary<string, Native.NativeStoredInput> StoredInputs() => (executable.InputContract?.Inputs ?? [])
            .Where(input => input.StorageDriverKey is not null)
            .ToDictionary(input => input.Name, input => new Native.NativeStoredInput(StorageOf(input.StorageDriverKey)!, InitialValue(input)), StringComparer.Ordinal);

        private static JsonNode? InitialValue(WorkflowDeclaredInput input) =>
            input.DefaultValue is { } value ? JsonSerializer.SerializeToNode(value)
            : !input.IsNullable && RefusesNull(new ValueTypeDescriptor(input.Type.Alias, input.Type.CollectionKind), out var typeDefault) ? typeDefault
            : null;

        /// <summary>Where a member with this storage driver key keeps its value; null where the run's own state does.</summary>
        internal static Native.NativeValueStorage? StorageOf(string? driverKey) => driverKey switch
        {
            null or WellKnownRuntimeDurableValueStorageDrivers.Json => null,
            WellKnownRuntimeDurableValueStorageDrivers.Memory => Native.NativeValueStorage.Memory,
            _ => Native.NativeValueStorage.In(driverKey)
        };

        /// <summary>
        /// Keeps a member of a node's result, or with "" all of it, where the variable or output it becomes keeps its value, so
        /// that the state holds no second copy. Where two disagree, memory-only wins.
        /// </summary>
        private static void KeepResult(Native.Node node, string member, Native.NativeValueStorage? storage)
        {
            if (storage is null) return;
            node.ResultStorage[member] = node.ResultStorage.TryGetValue(member, out var other) ? Stricter(other, storage) : storage;
            if (node.ResultStorage.ContainsKey("")) node.ResultStorage[""] = node.ResultStorage.Values.Aggregate(Stricter);

            static Native.NativeValueStorage Stricter(Native.NativeValueStorage one, Native.NativeValueStorage other) =>
                other == Native.NativeValueStorage.Memory ? other : one;
        }

        private JsonNode? InitialValue(RuntimeVariableDeclaration declaration, string node, Scope scope)
        {
            // A typed variable with no value reads its type's default (spec 1232 FR-001c, #6794).
            if (declaration.InitialBinding is not { } binding)
                return RefusesNull(declaration.Type, out var typeDefault) ? typeDefault : null;
            return MapBinding(binding, node, declaration.Name, scope) switch
            {
                null => null,
                Native.LiteralBinding literal => literal.Value,
                _ => throw NativeMappingRefusedException.Binding(node, declaration.Name,
                    $"The initial value of variable '{declaration.Name}' is not a literal. Give it a literal default value."),
            };
        }

        /// <summary>
        /// Whether a variable's declared type refuses null (spec 1232): a Boolean or a number, whose default is
        /// <paramref name="typeDefault"/>, or a date, time, duration or Guid, which has none. Any other type accepts null on
        /// this host, which reads no type registry here (#6794).
        /// </summary>
        private static bool RefusesNull(ValueTypeDescriptor type, out JsonNode? typeDefault)
        {
            typeDefault = null;
            if (type.CollectionKind != CollectionKind.Single) return false;
            if (NullPolicyDefaults.TryGetTypeDefault(type.Alias, out var value))
            {
                typeDefault = JsonSerializer.SerializeToNode(value, value!.GetType());
                return true;
            }
            return type.Alias is "DateTime" or "System.DateTime" or "DateTimeOffset" or "System.DateTimeOffset" or "DateOnly" or "System.DateOnly" or
                "TimeOnly" or "System.TimeOnly" or "TimeSpan" or "System.TimeSpan" or "Guid" or "System.Guid";
        }

        /// <summary>
        /// The null contract a write to a workflow variable keeps (spec 1232, #6794): a null faults with <c>VF-ACT-004</c>, or,
        /// under DefaultOnNull, writes the type's default where it has one.
        /// </summary>
        private void AddNullContract(Native.Node node, string nativeName, RuntimeVariableDeclaration declaration)
        {
            if (!RefusesNull(declaration.Type, out var typeDefault)) return;
            node.NullContracts[nativeName] = new Native.NullContract($"Variable '{declaration.Name}'",
                executable.ValuePolicies.DefaultOnNull ? typeDefault : null);
        }

        // ---- activity types --------------------------------------------------------------------------------------

        /// <summary>An intrinsic kind by its name in the designer's palette.</summary>
        private static string PaletteName(WorkflowIntrinsicKind kind) => kind switch
        {
            WorkflowIntrinsicKind.Set => "Set Variable",
            WorkflowIntrinsicKind.SetOutput => "Set Output",
            WorkflowIntrinsicKind.SetCorrelationId => "Set Correlation Id",
            WorkflowIntrinsicKind.SetInstanceName => "Set Instance Name",
            _ => kind.ToString(),
        };

        private static Type TypeOf(ExecutableNode node, IReadOnlyDictionary<string, Registration>? registrations,
            Func<string, Type?>? prototypeActivities)
        {
            var id = node.ExecutableNodeId;
            if (node.IntrinsicKind is { } kind)
                return kind switch
                {
                    WorkflowIntrinsicKind.Set => typeof(Native.SetVariable),
                    WorkflowIntrinsicKind.SetOutput => typeof(Native.SetOutput),
                    WorkflowIntrinsicKind.SetCorrelationId => typeof(Native.SetCorrelationId),
                    WorkflowIntrinsicKind.SetInstanceName => typeof(Native.SetInstanceName),
                    WorkflowIntrinsicKind.Finish => typeof(Native.Finish),
                    _ => throw NativeMappingRefusedException.Activity(id, $"{PaletteName(kind)} does not run on this host in release 1. Remove the node."),
                };
            if (StringComparer.Ordinal.Equals(node.DescriptorType, WellKnownRuntimeActivityConsumers.GraphActivity))
                return typeof(Native.GraphActivity);
            if (registrations is not null)
            {
                var registration = registrations[id];
                if (FindPrototype(registration) is { } fixtureShape)
                    return fixtureShape.ActivityType;
                if (ReadCompositeCompatibility(registration) is not null)
                    return typeof(Native.HostedComposite);
                if (LegacyActivitySource.BridgeFor(registration) is { } bridge)
                {
                    if (typeof(Elsa.Activities.IActivityImplementation).IsAssignableFrom(bridge.ActivityType) || ClrAlias(node) is not null)
                        return typeof(Native.RegisteredLeaf);
                }
                else if (UsesClrAuthoredAdapter(registration))
                {
                    if (ClrAlias(node) is not null)
                        return typeof(Native.RegisteredLeaf);
                }
                else
                {
                    if (registration.Descriptor.Kind == Elsa.Activities.ActivityKind.Composite)
                        return typeof(Native.HostedComposite);
                    if (registration.Descriptor.Kind is Elsa.Activities.ActivityKind.Leaf or Elsa.Activities.ActivityKind.Waiting)
                        return typeof(Native.RegisteredLeaf);
                }
                throw NativeMappingRefusedException.Registration(id,
                    $"This host does not run the implementation registered for {node.ActivityType} {registration.Descriptor.Version} yet.");
            }
            if (prototypeActivities?.Invoke(node.ActivityType) is { } prototype)
                return prototype;
            if (node.Structure is not null || node.ChildSlots.Count != 0)
                throw NativeMappingRefusedException.Registration(id,
                    $"Install a compatible registration for composite {node.ActivityType} {node.ActivityTypeVersion} in this host's activity registry.");
            if (prototypeActivities is null)
                throw NativeMappingRefusedException.Registration(id,
                    $"Install a compatible registration for {node.ActivityType} at pinned version {node.ActivityTypeVersion}, or republish the workflow from source.");
            // Simulator fixtures bind explicitly supplied callbacks for their compiled CLR leaves.
            if (HostedRef(node) is not null)
                return typeof(Native.RegisteredLeaf);

            throw NativeMappingRefusedException.Activity(id,
                $"{node.ActivityType} is an activity this host does not know. Remove the node, or replace it with an activity this host runs.");
        }

        // Older compiled CLR contracts retain their result and outcome shape. An alias describes that
        // shape. Execution requires the factory from an installed registration.
        private static Native.HostedActivityRef? HostedRef(ExecutableNode node, Elsa.Activities.ActivityDescriptor? descriptor = null) =>
            ClrAlias(node) is { } alias
                ? new(alias, External: node.ActivityContract!.SideEffectProfile != SideEffectProfile.ReplaySafe)
                {
                    Outcomes = [.. node.ActivityContract.Outcomes],
                    ResultRequired = node.ActivityContract.Result.IsRequired,
                    RequiredResultPaths = [.. node.ActivityContract.Result.Projections.Values.Where(projection => projection.IsRequired)
                        .OrderBy(projection => projection.Key, StringComparer.Ordinal)
                        .Select(projection => new Native.RequiredResultPath(projection.Path == "$" ? "" : projection.Path,
                            IsNullable: IsNullableProjection(projection, descriptor)))],
                    ProtectedInputs = node.InputBindings.Values.Where(RequiresProtectedValue).Select(binding => binding.InputKey)
                        .Order(StringComparer.Ordinal).ToArray() is { Length: > 0 } protectedInputs ? protectedInputs : null
                }
                : null;

        // Legacy publications record required presence and the wire type. For nullable reference outputs,
        // only the registered CLR descriptor records whether a present JSON null is a valid value.
        private static bool IsNullableProjection(ActivityResultProjectionContract projection, Elsa.Activities.ActivityDescriptor? descriptor) =>
            descriptor?.Outputs.Any(output => output.Key == projection.Key && output.Path == projection.Path && output.IsNullable &&
                TypeAliasConvention.ReadAlias(output.Type) == projection.Type.Alias &&
                string.Equals(output.CollectionKind ?? nameof(CollectionKind.Single), projection.Type.CollectionKind.ToString(),
                    StringComparison.OrdinalIgnoreCase)) == true;

        // The type alias of a CLR node whose descriptor, pinned contract and activation agree on it; null for any other node.
        private static string? ClrAlias(ExecutableNode node)
        {
            var kind = typeof(ClrActivityDescriptor).FullName;
            if (node.DescriptorType != WellKnownRuntimeActivityConsumers.ClrActivity ||
                node.DescriptorSchemaVersion != RuntimeActivityDescriptor.InitialSchemaVersion ||
                node.ActivityContract is not { } contract || contract.ActivityTypeKey != node.ActivityType ||
                contract.ContractVersion != node.ActivityTypeVersion ||
                contract.DescriptorKind != kind || contract.Activation.DescriptorKind != kind ||
                node.DescriptorPayload.ValueKind != JsonValueKind.Object ||
                !node.DescriptorPayload.TryGetProperty("typeAlias", out var value) ||
                value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } alias ||
                alias != node.ActivityType || contract.Activation.Capability != alias ||
                !JsonElement.DeepEquals(contract.DescriptorPayload, node.DescriptorPayload) ||
                !HasClrPayloadShape(node))
                return null;

            return alias;
        }

        // A placed CLR activity carries the exact provenance stamped by ActivityTemplatePlacer, as well as its alias.
        // Match every stamp field to the executable metadata and reject additional descriptor members.
        private static bool HasClrPayloadShape(ExecutableNode node)
        {
            var count = node.DescriptorPayload.EnumerateObject().Count();
            return count == 1 || count == 6 &&
                Matches("definitionId") && Matches("definitionVersionId") && Matches("version", node.ActivityTypeVersion) &&
                Matches("templateHash") && Matches("sourceReferenceId");

            bool Matches(string property, string? expected = null) =>
                node.Metadata.TryGetValue($"activity.{property}", out var stamp) &&
                !string.IsNullOrWhiteSpace(stamp) && (expected is null || stamp == expected) &&
                node.DescriptorPayload.TryGetProperty(property, out var value) &&
                value.ValueKind == JsonValueKind.String && value.GetString() == stamp;
        }

        // ---- nodes -----------------------------------------------------------------------------------------------

        public Native.Node MapNode(ExecutableNode source, Scope scope)
        {
            var id = source.ExecutableNodeId;
            var type = _types[id];
            var prototype = PrototypeShape(type, id);
            HasPrototypeShapes |= prototype is not null;
            var child = prototype?.SelectTestChild(source, _testRunChildren[id], requireTestRunChildren);
            var composite = type == typeof(Native.HostedComposite) ? registrations![id].Descriptor : null;
            var registration = registrations?.GetValueOrDefault(id);
            if (registration is not null) kernelRegistry?.ValidateInputs(source);
            if (composite is not null) RequireCompositeShape(source, registration!);
            var descriptor = registration?.Descriptor;
            var leaf = type == typeof(Native.RegisteredLeaf)
                ? LeafRef(source, registration, executable.ValuePolicies.DefaultOnNull) with { UsesInvocationIdentity = registration?.UsesInvocationIdentity == true }
                : null;
            var workflowState = source.DescriptorType == Elsa.Activities.ActivityRegistry.CatalogConsumer &&
                source.DescriptorPayload.ValueKind == JsonValueKind.Object &&
                source.DescriptorPayload.TryGetProperty("accessesWorkflowState", out var state) && state.ValueKind == JsonValueKind.True;
            // The legacy adapter retains the already-published CLR capability. Script consumers carry body-specific plans.
            workflowState |= source.ActivityContract?.AccessesWorkflowState == true && descriptor?.AccessesWorkflowState == true &&
                registration is not null && LegacyActivitySource.BridgeFor(registration) is not null;
            if (workflowState)
            {
                if (leaf is null || descriptor is not { AccessesWorkflowState: true, Kind: Elsa.Activities.ActivityKind.Leaf, IsTrigger: false })
                    throw NativeMappingRefusedException.Registration(id, "Install an inline leaf registration that preserves its pinned workflow-state declaration.");
                if (leaf.Background is not null || source.Structure is not null || scope.Graph is not null ||
                    source.Metadata.GetValueOrDefault(RuntimeMetadataKeys.ActivityExecutionScope) == RuntimeMetadataKeys.ActivityExecutionScopeClosed)
                    throw NativeMappingRefusedException.Activity(id, "Workflow state requires an inline leaf outside a closed reusable graph.");
                leaf = leaf with { AccessesWorkflowState = true };
            }
            var node = new Native.Node(id, type)
            {
                DeclaredActivityType = source.ActivityType,
                TestRunChild = child,
                WorkflowReferencePins = ReadWorkflowReferencePins(source, registration),
                RegisteredFirstBurst = descriptor is null ? null : descriptor.EffectFree || descriptor.WaitsOnTimerOnly,
                Hosted = leaf ?? (composite is null ? null : CompositeRef(source, registration!)),
                PreExecutionRefusal = registration is null ? null : RegisteredInputAdmission.Check(source, registration,
                    scope.Graph is not null ||
                    source.Metadata.GetValueOrDefault(RuntimeMetadataKeys.ActivityExecutionScope) == RuntimeMetadataKeys.ActivityExecutionScopeClosed),
                Structure = composite is not null && source.Structure is { } structure ? ToNode(structure.Payload) : null,
                FaultsOnLostUpdate = source.Metadata.GetValueOrDefault(Elsa.Workflows.Runtime.Core.Constants.RuntimeMetadataKeys.LostUpdateMode) == Elsa.Workflows.Runtime.Core.Constants.RuntimeMetadataKeys.LostUpdateModeFault
            };
            if (source.IntrinsicKind is not null)
            {
                if (source.ChildSlots.Any(slot => slot.Activities.Count != 0))
                    throw NativeMappingRefusedException.Activity(id, "An intrinsic node with children does not run on this host. Remove its children.");
                MapIntrinsic(source, node, scope);
            }
            else
            {
                var children = new Children(source);
                var consumed = MapStructure(source, node, children, scope);
                children.RequireAllPlaced();
                if (composite is not null && kernelRegistry is not null)
                    PrepareComposite(source, node, registration!);
                if (type != typeof(Native.GraphActivity)) MapInputs(source, node, consumed, scope);
            }
            MapCaptures(source, node, scope);
            node.Script = ScriptAccess(source, node, scope);
            return node;
        }

        private void PrepareComposite(ExecutableNode source, Native.Node node, Registration registration)
        {
            StructuralPreparation? preparation;
            IReadOnlyList<string> entries;
            string? refusal;
            try
            {
                var placements = source.ChildSlots.SelectMany(slot => slot.Activities.Select(child => (slot.Name, child.ExecutableNodeId))).ToArray();
                entries = kernelRegistry!.StartChildren(registration, source.Structure?.Payload, source.InputBindings.Keys, placements, out refusal);
                preparation = kernelRegistry.Prepare(source);
            }
            catch (StructuralPreparationException invalid)
            {
                throw NativeMappingRefusedException.Activity(invalid.Node, invalid.Message);
            }
            catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
            {
                throw NativeMappingRefusedException.Activity(node.Id,
                    $"The registered composite '{registration.Descriptor.Type}' could not describe its start children. Check the compiled structure and installed registration.");
            }

            if (refusal is not null)
                throw NativeMappingRefusedException.Activity(node.Id, refusal);

            node.CompositeStartChildren = Resolve(entries);
            if (preparation is not null)
            {
                node.PreparedStructure = ToNode(preparation.Structure);
                node.CompositeDirectStarts = Resolve(preparation.DirectStartChildren);
                node.CompositeScheduledStartPaths = Resolve(preparation.ScheduledStartPaths);
            }

            List<Native.Node> Resolve(IReadOnlyList<string> ids)
            {
                var result = new List<Native.Node>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var id in ids)
                {
                    if (!seen.Add(id) || node.Children.FirstOrDefault(child => child.Id == id) is not { } child)
                        throw NativeMappingRefusedException.Activity(node.Id, "A registered composite's start children must be distinct direct children.");
                    result.Add(child);
                }
                return result;
            }
        }

        private static readonly VariableReadFallback EveryVisibleVariable = new([]);

        /// <summary>
        /// The workflow state a script node may use (#6792, spec 1264), from what publication pinned on the node: its body
        /// read plan, its may-write set or mark, and its workflow-state access. Null for a node that is no script node (its
        /// script result input is not pinned) or that uses none of these. The variables are
        /// the names its body reads literally, each resolved where it was pinned, then its computed-read candidates, then
        /// every variable visible where it runs; a loop's item and index are read-only to it. A write to a workflow variable
        /// meets that variable's null contract, as a Set or a capture of it does. A script in a reusable activity's body has no
        /// <c>workflowState</c>: placement refuses a direct use there (VF-STATE-002) and leaves an indirect one to a capability
        /// that refuses every call, which this is. Names no activity type.
        /// </summary>
        /// <remarks>Interim piece of ADR 0101 slice 3 (#6779).</remarks>
        private Native.ScriptAccess? ScriptAccess(ExecutableNode source, Native.Node node, Scope scope)
        {
            var metadata = source.Metadata;
            if (!metadata.ContainsKey(Elsa.Workflows.Runtime.Core.Constants.RuntimeMetadataKeys.ScriptResultInputKey)) return null;
            var plan = ScriptBodyReadPlan.Of(source);
            var writes = metadata.ContainsKey(Elsa.Workflows.Runtime.Core.Constants.RuntimeMetadataKeys.MayWriteVariables) ||
                metadata.ContainsKey(Elsa.Workflows.Runtime.Core.Constants.RuntimeMetadataKeys.MayWriteEveryVisibleVariable);
            var accessesState = metadata.GetValueOrDefault("accessesWorkflowState") == "true";
            if (plan is null && !writes && !accessesState) return null;
            var workflowState = accessesState && scope.Graph is null;
            var variables = new List<Native.HostVariableRead>();
            void Add(Native.HostVariableRead read)
            {
                if (!variables.Any(known => StringComparer.Ordinal.Equals(known.Name, read.Name))) variables.Add(read);
            }

            const string pinned = "variables.";
            foreach (var (key, binding) in plan?.Parameters ?? new Dictionary<string, VariableExpressionParameterBinding>())
                if (key.StartsWith(pinned, StringComparison.Ordinal))
                    Add(new(key[pinned.Length..], ResolveVariable(binding.VariableKey, binding.DeclaringScopeNodeId, scope, out var refusal), refusal));
            if (plan?.VariableReadFallback is { Candidates.Count: > 0 } fallback)
                foreach (var read in VariableReads(fallback, scope)!) Add(read);
            foreach (var read in VariableReads(EveryVisibleVariable, scope)!) Add(read);

            var readOnly = new List<string>();
            foreach (var (loop, type) in scope.Loops)
                if (IterationNames(loop, type) is { Count: > 0 } iteration)
                    foreach (var name in iteration.Where(name => Declares(loop, type, name) && !readOnly.Contains(name, StringComparer.Ordinal)))
                        readOnly.Add(name);

            foreach (var container in scope.Containers)
                foreach (var declaration in container.Variables.Values)
                {
                    var name = ContainerName(container.Node, declaration.VariableKey);
                    if (variables.Any(read => read.Variable == name && !readOnly.Contains(read.Name, StringComparer.Ordinal)))
                        AddNullContract(node, name, declaration);
                }
            if (scope.Graph is null)
                foreach (var declaration in _variables.Values)
                    if (variables.Any(read => read.Variable == NativeName(declaration.Name) && !readOnly.Contains(read.Name, StringComparer.Ordinal)))
                        AddNullContract(node, NativeName(declaration.Name), declaration);
            return new Native.ScriptAccess(variables, readOnly, workflowState)
            {
                WriteTargets = PublishedWriteTargets(source, scope, plan)
            };
        }

        private IReadOnlySet<string>? PublishedWriteTargets(ExecutableNode source, Scope scope, ScriptBodyReadPlan? plan)
        {
            if (source.Metadata.GetValueOrDefault(RuntimeMetadataKeys.MayWriteEveryVisibleVariable) == "true") return null;
            if (!source.Metadata.TryGetValue(RuntimeMetadataKeys.MayWriteVariables, out var material))
            {
                // A placed occurrence carries the closed body's fallback without a workflow-level write pin.
                // Use the same lexical bindings as its reads. The mapper excludes the caller and keeps iteration variables read-only.
                return scope.Graph is not null && plan is { Parameters.Count: 0, VariableReadFallback.Candidates.Count: 0 }
                    ? null
                    : new HashSet<string>(StringComparer.Ordinal);
            }
            var targets = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                using var document = JsonDocument.Parse(material);
                foreach (var target in document.RootElement.EnumerateArray())
                {
                    var key = target.GetProperty("variableKey").GetString();
                    var declaringScope = target.GetProperty("scopeId").GetString();
                    if (key is null || declaringScope is null) throw new JsonException();
                    if (ResolveVariable(key, declaringScope, scope, out _) is { } variable) targets.Add(variable);
                }
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
            {
                throw NativeMappingRefusedException.Activity(source.ExecutableNodeId, "The published variable write plan cannot be read. Republish the workflow.");
            }
            return targets;
        }

        private Native.HostedActivityRef LeafRef(ExecutableNode source, Registration? registration, bool defaultOnNull)
        {
            RequireHostedShape(source);
            var bridge = registration is null ? null : LegacyActivitySource.BridgeFor(registration);
            var descriptor = registration?.Descriptor;
            if (bridge is not null ? !typeof(Elsa.Activities.IActivityImplementation).IsAssignableFrom(bridge.ActivityType)
                : registration is not null && UsesClrAuthoredAdapter(registration))
                descriptor = null;
            if (descriptor is not null && source.Structure is not null)
                throw NativeMappingRefusedException.Activity(source.ExecutableNodeId, $"The leaf '{descriptor.Type}' declares no structure.");
            var nullPolicyClass = bridge?.ActivityType;
            if (nullPolicyClass is null && registration is
                {
                    FactoryBindsDeclaredImplementation: true,
                    ImplementationType: { IsClass: true, IsAbstract: false } implementation
                } && registration.BindingImplementationType == implementation &&
                !typeof(Elsa.Activities.CompositeActivity).IsAssignableFrom(implementation))
            {
                var waiting = typeof(Elsa.Activities.IStatefulActivity).IsAssignableFrom(implementation);
                if (registration.Descriptor.Kind == Elsa.Activities.ActivityKind.Waiting && waiting ||
                    registration.Descriptor.Kind == Elsa.Activities.ActivityKind.Leaf && !waiting &&
                    typeof(Elsa.Activities.IActivity).IsAssignableFrom(implementation))
                    nullPolicyClass = implementation;
            }

            var leaf = descriptor is not null
                ? new Native.HostedActivityRef(descriptor.Type, External: descriptor.SideEffects != Elsa.Activities.SideEffectProfile.ReplaySafe)
                {
                    Outcomes = [.. ResolveOutcomes(source, registration!).Order(StringComparer.Ordinal)],
                    ResultRequired = source.ActivityContract?.Result.IsRequired == true,
                    RequiredResultPaths = [.. descriptor.Outputs.Where(output => output.IsRequired)
                        .OrderBy(output => output.Key, StringComparer.Ordinal)
                        .Select(output => new Native.RequiredResultPath(output.Path is null or "$" ? "" : output.Path, output.IsNullable))],
                    RequiredNullRefusals = nullPolicyClass is null ? Native.HostedActivityRef.NoRequiredNullRefusals
                        : RegisteredLeafInvocation.RequiredNullRefusals(nullPolicyClass, descriptor, defaultOnNull),
                    ProtectedInputs = source.InputBindings.Values.Where(RequiresProtectedValue).Select(binding => binding.InputKey)
                        .Order(StringComparer.Ordinal).ToArray()
                }
                : HostedRef(source, registration?.Descriptor)!;

            return leaf with
            {
                PreserveAbsentCaptures = bridge?.Declaration?.PreserveAbsentCaptures,
                PinnedVersion = registration is null ? null : source.ActivityTypeVersion,
                ActivationRegistration = registration,
                Waiting = registration?.Descriptor.Kind == Elsa.Activities.ActivityKind.Waiting,
                KeyPrefix = registration?.KeyPrefix,
                WorkflowReferenceInputs = registration?.Descriptor.Inputs.Where(input => input.WorkflowReference)
                    .Select(input => input.Key).Order(StringComparer.Ordinal).ToArray() ?? [],
                UsesScripts = source.Metadata.ContainsKey(RuntimeMetadataKeys.ScriptResultInputKey),
                Secrets = CredentialSecrets(source, descriptor),
                Background = BackgroundPlacement(source, registration),
                UsesInvocationVariables = registration is { UsesInvocationVariables: true, Descriptor.Kind: Elsa.Activities.ActivityKind.Leaf }
            };
        }

        // A structure input on the old activity contract is refused here, naming the node: an installed
        // composite runs through Elsa.Activities.CompositeActivity (spec 1265).
        private static void RequireHostedShape(ExecutableNode source)
        {
            var id = source.ExecutableNodeId;
            if (source.ActivityContract?.Inputs.Values.Where(input => input.IsStructureInput).MinBy(input => input.Key, StringComparer.Ordinal) is { } structure)
                throw NativeMappingRefusedException.Binding(id, structure.Key,
                    $"This activity {RegisteredLeafInvocation.Describe(InstalledActivityGap.StructureInput)} ('{structure.Key}') on the old activity contract, which has " +
                    "no callbacks for its children. Derive it from Elsa.Activities.CompositeActivity and register it with AddActivity to run it on this host.");
        }

        // Spec 1263: a secret bound to a credential input of an installed activity stays a reference on the node, and the host
        // resolves it each time the activity runs. Null when no credential input is bound to a secret. A secret bound to any
        // other input reaches MapSource, which refuses it.
        private static IReadOnlyDictionary<string, Native.NativeSecretReference>? CredentialSecrets(ExecutableNode source, Elsa.Activities.ActivityDescriptor? descriptor)
        {
            var secrets = source.InputBindings
                .Where(pair => pair.Value is { Source: RuntimeInputBindingSource.SecretRead, Secret: not null } &&
                    (descriptor?.Inputs.FirstOrDefault(input => input.Key == pair.Key)?.IsCredential ??
                     (source.ActivityContract?.Inputs.GetValueOrDefault(pair.Key)?.IsCredential == true)))
                .ToDictionary(pair => pair.Key, pair => new Native.NativeSecretReference(pair.Value.Secret!.Name, pair.Value.Secret.TypeName, pair.Value.Secret.Scope),
                    StringComparer.Ordinal);
            return secrets.Count == 0 ? null : secrets;
        }

        private static Native.NativeBackgroundPlacement? BackgroundPlacement(ExecutableNode source, Registration? registration)
        {
            if (registration?.Descriptor.Background is { } declared)
                return new(declared.TimeoutInput, declared.DefaultTimeoutMilliseconds, declared.TimeoutOutcome);
            if (source.ExecutionPlacement != ActivityExecutionPlacement.Background)
                return null;
            if (source.DescriptorType == Elsa.Activities.ActivityRegistry.CatalogConsumer)
                throw NativeMappingRefusedException.Registration(source.ExecutableNodeId,
                    $"The installed activity does not declare background placement. Register an activity that declares [Background].");
            // Legacy CLR publications pinned the workflow author's placement separately from the activity declaration.
            return new();
        }

        /// <summary>
        /// What an installed composite's node may hold on this host (spec 1265): children only in the slots its registration
        /// declares, a compiled structure of the kind and schema it declares, no credential or connection input and no
        /// background placement, since a composite decides over its children and calls nothing outside.
        /// </summary>
        private static void RequireCompositeShape(ExecutableNode source, Registration registration)
        {
            var descriptor = registration.Descriptor;
            var id = source.ExecutableNodeId;
            if (source.ExecutionPlacement != ActivityExecutionPlacement.Inline)
                throw NativeMappingRefusedException.Activity(id,
                    $"{descriptor.Type} has child activities and runs inside the run's turn, so it cannot be placed in the background. Turn off running it in the background.");
            if (descriptor.Inputs.Where(input => input.IsCredential || input.ConnectionType is not null)
                    .OrderBy(input => input.Key, StringComparer.Ordinal).FirstOrDefault() is { } outside)
                throw NativeMappingRefusedException.Binding(id, outside.Key,
                    $"{descriptor.Type} has child activities and a {(outside.IsCredential ? "credential" : "connection")} input ('{outside.Key}'). " +
                    "A composite decides over its children and calls nothing outside, so this host does not run it. Move the call into a child activity.");
            if (source.ChildSlots.FirstOrDefault(slot => !descriptor.Slots.Any(declared => declared.Key == slot.Name ||
                    declared.SlotNameTemplate is not null && slot.Name.StartsWith(declared.Key, StringComparison.Ordinal))) is { } unknown)
                throw NativeMappingRefusedException.Activity(id,
                    $"Child slot '{unknown.Name}' is not one {descriptor.Type} {descriptor.Version} declares. Move its children into a declared slot, or republish the workflow from source.");
            if (source.Structure is { } structure && !SupportsStructure(registration, structure))
                throw NativeMappingRefusedException.Activity(id,
                    $"The compiled structure '{structure.Kind}' at schema {structure.SchemaVersion} is not the one {descriptor.Type} {descriptor.Version} reads. Republish the workflow from source.");
        }

        // An installed composite as its node pins it: its type key and version, and the outcomes it may complete on.
        private static Native.HostedActivityRef CompositeRef(ExecutableNode source, Registration registration)
        {
            var descriptor = registration.Descriptor;
            var outcomes = ResolveOutcomes(source, registration);
            if (source.ActivityContract is { } contract) outcomes.UnionWith(contract.Outcomes);
            return new(descriptor.Type, External: false)
            {
                PinnedVersion = source.ActivityTypeVersion,
                Outcomes = [.. outcomes.Order(StringComparer.Ordinal)]
            };
        }

        private IReadOnlyDictionary<string, Native.TestRunChildSelection> ReadWorkflowReferencePins(ExecutableNode source,
            Registration? registration)
        {
            var previous = registration is null ? null : LegacyActivitySource.BridgeFor(registration)?.Declaration?.LegacyWorkflowReferenceMetadata;
            var pins = new Dictionary<string, Native.TestRunChildSelection>(StringComparer.Ordinal);
            foreach (var input in registration?.Descriptor.Inputs.Where(input => input.WorkflowReference) ?? [])
            {
                if (!source.Metadata.TryGetValue(WorkflowReferencePin.MetadataPrefix + input.Key, out var saved) &&
                    (previous?.GetValueOrDefault(input.Key) is not { } oldKey || !source.Metadata.TryGetValue(oldKey, out saved)))
                    continue;
                try
                {
                    if (JsonSerializer.Deserialize<WorkflowReferencePin>(saved, PayloadOptions) is { Executable: { } identity, Source: { } origin } &&
                        source.InputBindings.GetValueOrDefault(input.Key) is
                            { Source: RuntimeInputBindingSource.Literal, LiteralValue.ValueKind: JsonValueKind.String } target &&
                        origin.DefinitionId == target.LiteralValue.Value.GetString()?.Trim() &&
                        _testRunChildren[source.ExecutableNodeId].Any(dependency =>
                            dependency.ArtifactId == identity.ArtifactId && dependency.ArtifactHash == identity.ArtifactHash))
                    {
                        var selection = JsonSerializer.Serialize(identity);
                        if (ReadMaterialSelection(selection, identity.ArtifactId) is not null)
                        {
                            pins.Add(input.Key, new(identity.ArtifactId, origin.DefinitionId, selection));
                            continue;
                        }
                    }
                }
                catch (JsonException) { }
                throw NativeMappingRefusedException.Binding(source.ExecutableNodeId, input.Key,
                    "The stored workflow-reference pin does not match the compiled input and dependency. Republish the workflow from source.");
            }
            return pins;
        }

        /// <summary>Maps child slots and the remaining engine-owned boundaries.</summary>
        private IReadOnlySet<string> MapStructure(ExecutableNode source, Native.Node node, Children children, Scope scope)
        {
            var type = node.Type;
            if (type == typeof(Native.HostedComposite))
            {
                var childScope = WithCompositeVariables(source, node, scope);
                if (IterationNames(node.Id, type).Count != 0) childScope = childScope.InLoop(node.Id, type);
                foreach (var slot in source.ChildSlots)
                    foreach (var child in slot.Activities)
                        node.Children.Add(Slotted(MapNode(children.Take(child.ExecutableNodeId), childScope), slot.Name));
            }
            else if (type == typeof(Native.GraphActivity))
                MapGraph(source, node, children, scope);
            else
                return MapStandaloneComposite(source, node, children, scope);
            return NoConsumedInputs;
        }

        private static readonly IReadOnlySet<string> NoConsumedInputs = new HashSet<string>(StringComparer.Ordinal);
        private static readonly RuntimeVariableDeclarationProjector DeclarationProjector = new();

        private static IReadOnlyDictionary<string, RuntimeVariableDeclaration>? ScopeDeclarations(ExecutableNode source, Registration registration)
        {
            if (registration.Descriptor.Structure?.SupportsScopedVariables != true) return null;
            try
            {
                if (source.Structure?.ScopeDeclarations is { } declared)
                    return DeclarationProjector.ProjectDeclarations(declared);
                return ReadCompositeCompatibility(registration)?.ReadsPayloadDeclarations == true
                    ? DeclarationProjector.ProjectDeclarations(source)
                    : null;
            }
            catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or NullReferenceException)
            {
                throw NativeMappingRefusedException.Activity(source.ExecutableNodeId,
                    "The composite's compiled variable declarations cannot be read. Republish the workflow.");
            }
        }

        private Scope WithCompositeVariables(ExecutableNode source, Native.Node node, Scope scope)
        {
            if (ScopeDeclarations(source, registrations![node.Id]) is not { Count: > 0 } declarations)
                return scope;

            var variables = new Dictionary<string, Native.NativeCompositeVariable>(StringComparer.Ordinal);
            foreach (var declaration in declarations.Values)
            {
                if (UnsupportedOutputPolicy(declaration.Policy) || declaration.InitialBinding is { } binding && RequiresProtectedValue(binding))
                    throw NativeMappingRefusedException.Binding(node.Id, declaration.Name,
                        "The composite's variable requires a protection policy this host cannot keep. Use an inline variable in this composite.");
                var name = ContainerName(node.Id, declaration.VariableKey);
                var material = JsonSerializer.SerializeToNode(declaration, PayloadOptions)!;
                variables.Add(name, new(material, InitialValue(declaration, node.Id, scope), StorageOf(declaration.StorageDriverKey)));
                _mappedContainerLabels.Add(name, declaration.Name);
            }
            node.CompositeVariables = variables;
            return scope.InContainer(new(node.Id, declarations));
        }

        // The delimiter cannot be confused with a part of the node id, or with an authored variable's name.
        private static string ContainerName(string node, string key) =>
            "@container:" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(node)) + ":" + key;

        private static RuntimeVariableDeclaration? ContainerDeclaration(string key, string declaringScope, Scope scope) =>
            scope.Containers.FirstOrDefault(container => container.Node == declaringScope)?.Variables.GetValueOrDefault(key);

        /// <summary>
        /// A GraphActivity's pinned descriptor as a <see cref="Native.GraphBoundary"/>. Its inputs are named by their reference
        /// keys, which is how the node binds them and how its body reads them; its variables by their names; its outputs by their
        /// reference keys, which is how its result names them.
        /// </summary>
        private void MapGraph(ExecutableNode source, Native.Node node, Children children, Scope scope)
        {
            var id = source.ExecutableNodeId;
            GraphDescriptor descriptor;
            try
            {
                descriptor = source.DescriptorPayload.Deserialize<GraphDescriptor>(PayloadOptions)
                             ?? throw NativeMappingRefusedException.Activity(id, "The GraphActivity descriptor is empty. Publish the workflow again.");
            }
            catch (JsonException invalid)
            {
                throw NativeMappingRefusedException.Activity(id, $"The GraphActivity descriptor does not read ({invalid.Message}). Publish the workflow again.");
            }
            var entry = !string.IsNullOrWhiteSpace(descriptor.EntryNodeId) ? descriptor.EntryNodeId : descriptor.EntryOccurrenceId;
            if (string.IsNullOrWhiteSpace(entry))
                throw NativeMappingRefusedException.Activity(id, "The GraphActivity descriptor names no entry node. Publish the activity and the workflow again.");

            var inputs = descriptor.Inputs ?? [];
            var variables = descriptor.Variables ?? [];
            var required = (descriptor.RequiredInputReferenceKeys ?? []).ToHashSet(StringComparer.Ordinal);
            var requiredOutputs = (descriptor.RequiredOutputReferenceKeys ?? []).ToHashSet(StringComparer.Ordinal);
            var inputKeys = inputs.Select(input => input.ReferenceKey).ToHashSet(StringComparer.Ordinal);
            var variableNames = variables.ToDictionary(variable => variable.ReferenceKey, variable => variable.Name, StringComparer.Ordinal);
            var mappings = (descriptor.OutputMappings ?? []).ToDictionary(mapping => mapping.OutputReferenceKey, mapping => mapping.Source, StringComparer.Ordinal);

            // Supplied inputs are read where the GraphActivity is placed, in the enclosing scope.
            foreach (var (key, binding) in source.InputBindings.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (!inputKeys.Contains(key))
                    throw NativeMappingRefusedException.Binding(id, key, "The GraphActivity does not declare this input. Clear the input.");
                if (MapBinding(binding, id, key, scope) is { } mapped) node.Inputs[key] = mapped;
            }

            node.Graph = new Native.GraphBoundary
            {
                Inputs = [.. inputs.Select((input, index) => new Native.GraphInput(input.ReferenceKey, required.Contains(input.ReferenceKey),
                    // A supplied input needs its default only where a memory-only value starts over.
                    input.Default is { } fallback && (!node.Inputs.ContainsKey(input.ReferenceKey) || IsDirectGraphBinding(fallback.Syntax) ||
                        StorageOf(input.StorageDriverKey) == Native.NativeValueStorage.Memory)
                        ? GraphExpression(id, input.ReferenceKey, fallback, variableNames,
                        outputs: false, input.Type, inputs.Take(index)) : null, StorageOf(input.StorageDriverKey)))],
                Variables = [.. variables.Select(variable => new Native.GraphVariable(variable.Name,
                    variable.InitialValue is { } initial ? GraphExpression(id, variable.Name, initial, variableNames, outputs: false) : null,
                    StorageOf(variable.StorageDriverKey)))],
                Outputs = [.. (descriptor.Outputs ?? []).Select(output => new Native.GraphOutput(output.ReferenceKey,
                    mappings.TryGetValue(output.ReferenceKey, out var mapping) ? GraphExpression(id, output.ReferenceKey, mapping, variableNames,
                        outputs: true, output.Type, inputs) : null,
                    requiredOutputs.Contains(output.ReferenceKey), StorageOf(output.StorageDriverKey)))],
                OutcomeMappings = (descriptor.OutcomeMappings ?? []).ToDictionary(m => m.SourceOutcomeName, m => m.BoundaryOutcomeName, StringComparer.Ordinal),
                CompleteOutcomes = (descriptor.CompleteOutcomes ?? []).ToDictionary(m => m.ReferenceKey, m => m.BoundaryOutcomeName, StringComparer.Ordinal),
            };

            foreach (var output in node.Graph.Outputs) KeepResult(node, output.Name, output.Storage);

            // The body sees nothing outside its boundary, the loops around the GraphActivity included.
            var body = new Scope(new GraphScope(id, inputKeys, variableNames,
                node.Graph.Variables.ToDictionary(variable => variable.Name, variable => variable.Storage, StringComparer.Ordinal)), []);
            node.Children.Add(MapNode(children.Take(entry), body));
        }

        private static bool IsDirectGraphBinding(string syntax) =>
            string.Equals(syntax, "Literal", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(syntax, "Object", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(syntax, "Input", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(syntax, "Variable", StringComparison.OrdinalIgnoreCase);

        // A boundary's defaults, initial values and output mappings are authored expressions: the descriptor pins their syntax and value.
        private Native.Binding GraphExpression(string node, string member, GraphExpressionPayload expression,
            IReadOnlyDictionary<string, string> variables, bool outputs, JsonElement type = default, IEnumerable<GraphInputPayload>? inputs = null)
        {
            var syntax = expression.Syntax;
            if (string.Equals(syntax, "Literal", StringComparison.OrdinalIgnoreCase) || string.Equals(syntax, "Object", StringComparison.OrdinalIgnoreCase))
                return new Native.LiteralBinding(ToNode(expression.Value));
            if (string.Equals(syntax, "Input", StringComparison.OrdinalIgnoreCase) && expression.Value.ValueKind == JsonValueKind.Object &&
                expression.Value.TryGetProperty("referenceKey", out var key) && key.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(key.GetString()))
                return new Native.VariableBinding(key.GetString()!);
            if (outputs && string.Equals(syntax, "Variable", StringComparison.OrdinalIgnoreCase) &&
                VariableReference.TryParse(expression.Value, out var reference) && reference is not null &&
                (reference.IsWorkflowScope || reference.DeclaringScopeId == LegacyGraphScopeId) && variables.TryGetValue(reference.ReferenceKey, out var name))
                return new Native.VariableBinding(name);
            // These are boundary references rather than portable source.
            if (string.Equals(syntax, "Input", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(syntax, "Variable", StringComparison.OrdinalIgnoreCase))
                throw NativeMappingRefusedException.Binding(node, member, $"The reusable activity's {syntax} binding is unsupported or invalid here. Choose a valid binding for this member.");
            // A variable's initial value keeps its direct forms; only input defaults and output mappings run a language.
            if (inputs is null)
                throw NativeMappingRefusedException.Binding(node, member, $"The initial value of the reusable activity's variable '{member}' cannot use {syntax} on this host. Use a literal or an input.");

            var kind = outputs ? "output" : "input default";
            EnsureExpressionLanguage(syntax, node, member, $"reusable {kind}");
            if (!PortableExpressionSource.TryRead(expression.Value, allowReferenceKeys: outputs, out var source))
                throw NativeMappingRefusedException.Binding(node, member, $"The reusable {kind} '{member}' requires valid portable expression source.");

            ValueTypeDescriptor target;
            try
            {
                target = type.ValueKind == JsonValueKind.Object
                    ? type.Deserialize<ValueTypeDescriptor>(JsonBaseline.Options) ?? throw new JsonException()
                    : throw new JsonException();
            }
            catch (Exception error) when (error is JsonException or ArgumentException)
            {
                throw NativeMappingRefusedException.Binding(node, member, $"The reusable {kind} '{member}' requires a valid declared result type.");
            }

            var arguments = new List<Native.HostParameter>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var input in inputs)
            {
                var argumentName = source.UsesReferenceKeys ? input.ReferenceKey : input.Name ?? input.ReferenceKey;
                if (string.IsNullOrWhiteSpace(argumentName) || !names.Add(argumentName))
                    throw NativeMappingRefusedException.Binding(node, member, $"The reusable {kind} '{member}' has a blank or duplicate argument name.");
                arguments.Add(new(argumentName, new Native.VariableBinding(input.ReferenceKey)));
            }

            return new Native.HostExpressionBinding(syntax, source.Text, arguments, target.Alias)
            {
                BoundaryResultType = type,
                VariableReads = outputs && variables.Count > 0
                    ? variables.Values.Select(name => new Native.HostVariableRead(name, name)).ToArray()
                    : null,
            };
        }

        // ---- intrinsics ------------------------------------------------------------------------------------------

        private void MapIntrinsic(ExecutableNode source, Native.Node node, Scope scope)
        {
            var id = source.ExecutableNodeId;
            var kind = source.IntrinsicKind!.Value;
            var expected = kind switch
            {
                WorkflowIntrinsicKind.Set or WorkflowIntrinsicKind.SetCorrelationId or WorkflowIntrinsicKind.SetInstanceName => new[] { WorkflowIntrinsicInputKeys.Value },
                WorkflowIntrinsicKind.SetOutput => [WorkflowIntrinsicInputKeys.Name, WorkflowIntrinsicInputKeys.Value],
                _ => [WorkflowIntrinsicInputKeys.Outcome],
            };
            if (source.InputBindings.Keys.FirstOrDefault(key => !expected.Contains(key, StringComparer.Ordinal)) is { } unknown)
                throw NativeMappingRefusedException.Binding(id, unknown, $"{PaletteName(kind)} has no such input. Clear the input.");

            Native.Binding Input(string key) =>
                source.InputBindings.TryGetValue(key, out var binding) ? MapBinding(binding, id, key, scope) ?? Native.Binding.Literal(null) : Native.Binding.Literal(null);

            Native.Binding LiteralText(string key) =>
                Input(key) is Native.LiteralBinding { Value: JsonValue value } literal && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
                    ? literal
                    : throw NativeMappingRefusedException.Binding(id, key, $"{PaletteName(kind)} needs a literal, non-blank '{key}'. Type the value in.");

            switch (kind)
            {
                case WorkflowIntrinsicKind.Set:
                    var target = source.IntrinsicVariable!;
                    var targetName = VariableName(target.VariableKey, target.DeclaringScopeId, id, WorkflowIntrinsicInputKeys.Value, scope);
                    node.Inputs["Name"] = Native.Binding.Literal(targetName);
                    var targetDeclaration = target.DeclaringScopeId == WorkflowScopeId && scope.Graph is null
                        ? _variables.GetValueOrDefault(target.VariableKey)
                        : ContainerDeclaration(target.VariableKey, target.DeclaringScopeId, scope);
                    if (targetDeclaration is not null) AddNullContract(node, targetName, targetDeclaration);
                    node.Inputs["Value"] = Input(WorkflowIntrinsicInputKeys.Value);
                    break;
                case WorkflowIntrinsicKind.SetOutput:
                    var outputName = LiteralText(WorkflowIntrinsicInputKeys.Name);
                    node.Inputs[nameof(Native.SetOutput.Name)] = source.Descriptor.SchemaVersion == WorkflowIntrinsicDescriptorSchemas.ActivityOutput
                        ? MapScopedOutput(source, node, scope)
                        : outputName;
                    node.Inputs[nameof(Native.SetOutput.Value)] = Input(WorkflowIntrinsicInputKeys.Value);
                    break;
                case WorkflowIntrinsicKind.SetCorrelationId or WorkflowIntrinsicKind.SetInstanceName:
                    node.Inputs["Value"] = Input(WorkflowIntrinsicInputKeys.Value);
                    break;
                case WorkflowIntrinsicKind.Finish:
                    // A literal outcome is checked here; a computed one (spec 1248 FR-006) is read, and checked, where it runs.
                    var outcome = Input(WorkflowIntrinsicInputKeys.Outcome);
                    node.Inputs["Outcome"] = outcome is not Native.LiteralBinding { Value: var named } || named is JsonValue name && name.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
                        ? outcome
                        : throw NativeMappingRefusedException.Binding(id, WorkflowIntrinsicInputKeys.Outcome, "Finish needs an outcome. Type a non-blank name, or bind an expression that gives one.");
                    break;
            }
        }

        private static Native.Binding MapScopedOutput(ExecutableNode source, Native.Node node, Scope scope)
        {
            var id = source.ExecutableNodeId;
            if (scope.Graph is null)
                throw NativeMappingRefusedException.Activity(id, "This Set Output requires an enclosing reusable activity.");

            // Published Graph outputs are addressed by the pinned reference key. The authored name is display text.
            var descriptor = source.DescriptorPayload;
            if (descriptor.ValueKind != JsonValueKind.Object ||
                !descriptor.TryGetProperty("referenceKey", out var key) ||
                key.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(key.GetString()))
                throw NativeMappingRefusedException.Binding(id, WorkflowIntrinsicInputKeys.Name,
                    "This Set Output has no pinned output reference. Publish the reusable activity and workflow again.");
            if (!descriptor.TryGetProperty("isNullable", out var nullable) || nullable.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw NativeMappingRefusedException.Binding(id, WorkflowIntrinsicInputKeys.Value,
                    "This Set Output has no pinned output nullability. Publish the reusable activity and workflow again.");

            var value = source.InputBindings[WorkflowIntrinsicInputKeys.Value];
            if (UnsupportedOutputPolicy(value.EffectivePolicy) || value.Literal is { } literal && UnsupportedOutputPolicy(literal.Policy))
                throw NativeMappingRefusedException.Binding(id, WorkflowIntrinsicInputKeys.Value,
                    "This Set Output cannot preserve its value's protection policy. Bind a value that can be stored inline.");

            TypeReference? type;
            try
            {
                type = descriptor.TryGetProperty("type", out var typePayload) ? typePayload.Deserialize<TypeReference>(PayloadOptions) : null;
            }
            catch (JsonException)
            {
                type = null;
            }
            if (type is null || string.IsNullOrWhiteSpace(type.Alias) || !Enum.IsDefined(type.CollectionKind))
                throw NativeMappingRefusedException.Binding(id, WorkflowIntrinsicInputKeys.Value,
                    "This Set Output has no supported pinned output type. Publish the reusable activity and workflow again.");

            node.OutputAssignment = new(type.Alias, type.CollectionKind.ToString(), nullable.GetBoolean());
            return Native.Binding.Literal(key.GetString());
        }

        // ---- inputs, captures ------------------------------------------------------------------------------------

        private void MapInputs(ExecutableNode source, Native.Node node, IReadOnlySet<string> consumed, Scope scope)
        {
            if (node.PreExecutionRefusal is not null) return;
            var id = source.ExecutableNodeId;
            if (node.Hosted is not null)
            {
                // An installed activity reads its inputs by the keys its contract declares; each passes as it is bound.
                var bindings = source.InputBindings.OrderBy(pair => pair.Key, StringComparer.Ordinal);
                var registration = registrations?.GetValueOrDefault(id);
                var inputs = registration?.Descriptor.Inputs;
                var literalAdapters = registration is null ? null : LegacyActivitySource.BridgeFor(registration)?.Declaration?.LegacyLiteralInputAdapters;
                foreach (var (key, binding) in bindings)
                {
                    // A credential's secret is the host's to resolve when the activity runs (spec 1263), never a Native input.
                    if (node.Hosted.Secrets?.ContainsKey(key) == true) continue;
                    if (consumed.Contains(key) || MapBinding(binding, id, key, scope) is not { } mapped) continue;
                    if (mapped is Native.LiteralBinding { Value: null } &&
                        inputs?.Any(input => input.Key == key && input.OmitNullLiteral) == true)
                        continue;
                    if (literalAdapters?.GetValueOrDefault(key) is { } adapter)
                    {
                        if (mapped is not Native.LiteralBinding literal || adapter.Normalize(literal.Value) is not { } normalized)
                            throw NativeMappingRefusedException.Binding(id, key, adapter.Refusal);
                        mapped = new Native.LiteralBinding(normalized);
                    }
                    if (!node.Inputs.TryAdd(key, mapped))
                        throw NativeMappingRefusedException.Binding(id, key,
                            $"Two inputs of this activity are named '{key}' apart from case, which this host does not tell apart. Rename one of them.");
                }
                return;
            }
            var prototype = PrototypeShape(node.Type, id)
                ?? throw new InvalidOperationException($"No activity shape for {node.Type.Name}.");
            prototype.MapInputs(source, node, consumed, (binding, key) => MapBinding(binding, id, key, scope));
        }

        private void MapCaptures(ExecutableNode source, Native.Node node, Scope scope)
        {
            var id = source.ExecutableNodeId;
            foreach (var capture in source.OutputCaptures.Values.OrderBy(capture => capture.OutputName, StringComparer.Ordinal))
            {
                var conversion = ConversionOf(capture.ConversionPlan, id, capture.OutputName);
                string variable;
                if (capture.ValueId.StartsWith(GraphVariableValueIdPrefix, StringComparison.Ordinal) && scope.Graph is { } graph &&
                    graph.Variables.TryGetValue(capture.ValueId[GraphVariableValueIdPrefix.Length..], out var graphVariable))
                {
                    // A capture writes by name too, so inside a loop that declares the name it would write the loop's own.
                    if (HidingLoop(graphVariable, scope) is { } hiding)
                        throw NativeMappingRefusedException.Binding(id, capture.OutputName, HiddenBodyVariable(graphVariable, graph.Node, hiding));
                    variable = graphVariable;
                }
                else if (capture.ValueId.StartsWith(WorkflowVariableValueIdPrefix, StringComparison.Ordinal) && scope.Graph is null &&
                         executable.WorkflowVariables.Any(declaration => declaration.Name == capture.ValueId[WorkflowVariableValueIdPrefix.Length..]))
                    variable = NativeName(capture.ValueId[WorkflowVariableValueIdPrefix.Length..]);
                else
                {
                    var target = capture.ValueId.StartsWith(GraphVariableValueIdPrefix, StringComparison.Ordinal) ? capture.ValueId[GraphVariableValueIdPrefix.Length..]
                        : capture.ValueId.StartsWith(WorkflowVariableValueIdPrefix, StringComparison.Ordinal) ? capture.ValueId[WorkflowVariableValueIdPrefix.Length..]
                        : capture.ValueId;
                    throw NativeMappingRefusedException.Binding(id, capture.OutputName,
                        $"The output is captured into variable '{target}', which is neither a workflow variable nor a variable of the reusable activity this node is in. Capture it into a workflow variable.");
                }
                var path = ResultPath(id, capture.OutputName, null, id, capture.OutputName).Path;
                var member = path.Split('.', 2)[0];
                node.Captures[variable] = path;
                node.NullContracts.Remove(variable);
                if (scope.Graph is null && executable.WorkflowVariables.FirstOrDefault(declaration => NativeName(declaration.Name) == variable) is { } captured)
                {
                    AddNullContract(node, variable, captured);
                    KeepResult(node, member, StorageOf(captured.StorageDriverKey));
                }
                else KeepResult(node, member, scope.Graph?.VariableStorage[variable]);
                // The last capture into a variable is the one that writes it, and its plan the one that applies.
                if (conversion is not null) node.CaptureConversions[variable] = conversion;
                else node.CaptureConversions.Remove(variable);
            }
        }

        // ---- bindings --------------------------------------------------------------------------------------------

        /// <summary>The Native binding for a compiled one, or null for an absent literal, which leaves the Native input unbound.</summary>
        internal Native.Binding? MapBinding(RuntimeInputBinding binding, string node, string input, Scope scope) =>
            Converted(MapSource(binding, node, input, scope), ConversionOf(binding.ConversionPlan, node, input), node, input) switch
            {
                // The designer's run time reads an expression's result as the plan's source type before it widens it, so
                // a script that gives 2^40 under an Int32 to Int64 plan fails there. This host's evaluator checks no
                // result against its type, so the widening checks the number against the source type itself.
                Native.ConvertedBinding { Source: Native.HostExpressionBinding, Conversion: { Kind: Native.ConversionKind.Number } widening } converted
                    when ValueConversionCompatibility.NormalizeAlias(binding.ConversionPlan!.SourceType.Alias).TrimEnd('?') is var scalar && Native.Conversions.Scalars.Contains(scalar) =>
                    converted with { Conversion = widening with { Scalar = scalar } },
                var mapped => mapped,
            };

        /// <summary>
        /// A binding with its pinned conversion. A literal is converted here, so that what the mapper reads as a literal
        /// stays one, and a literal that does not convert is refused. Any other source converts where the node reads it.
        /// </summary>
        private static Native.Binding? Converted(Native.Binding? source, Native.Conversion? conversion, string node, string input, string? part = null)
        {
            if (source is null || conversion is null) return source;
            if (source is not Native.LiteralBinding literal) return new Native.ConvertedBinding(source, conversion) { Part = part };
            try { return new Native.LiteralBinding(Native.Conversions.Apply(conversion, literal.Value)); }
            catch (Native.NativeConversionException refused)
            {
                throw NativeMappingRefusedException.Binding(node, input, $"The literal{(part is null ? "" : $" of {part}")} does not convert: {refused.Message}. Type a value of the input's type.");
            }
        }

        private Native.Binding? MapSource(RuntimeInputBinding binding, string node, string input, Scope scope)
        {
            if (binding.ConversionPlan is null && binding.ConversionRequest is { Mode: not (ValueConversionMode.Auto or ValueConversionMode.None) } request)
                throw NativeMappingRefusedException.Binding(node, input, $"This host applies no {request.Mode} conversion. Remove the conversion.");
            var readsResult = binding.Source is RuntimeInputBindingSource.ActivityResult or RuntimeInputBindingSource.ActivityResultMember;
            var segments = readsResult ? binding.Selection?.Segments : Segments(binding.Selection, node, input);
            switch (binding.Source)
            {
                case RuntimeInputBindingSource.Literal:
                    return binding.Literal switch
                    {
                        null or { Presence: ValuePresence.Absent } => null,
                        { Presence: ValuePresence.ExplicitNull } => Native.Binding.Literal(null),
                        { Presence: ValuePresence.Present, InlineValue: { } value } => new Native.LiteralBinding(ToNode(value)),
                        _ => throw NativeMappingRefusedException.Binding(node, input, "This host reads literals stored inline only. Type the value in."),
                    };
                case RuntimeInputBindingSource.VariableRead or RuntimeInputBindingSource.VariableMember:
                    var variable = binding.Variable!;
                    // A transient value lives in one activation only, and this host keeps every variable in the instance's state.
                    if (binding.EffectivePolicy.Lifecycle == DurableValueLifecycle.None)
                        throw NativeMappingRefusedException.Binding(node, input,
                            $"Variable '{VariableLabel(variable.VariableKey, variable.DeclaringScopeId)}' is transient, which this host does not keep. Make the variable persistent.");
                    return new Native.VariableBinding(VariableName(variable.VariableKey, variable.DeclaringScopeId, node, input, scope)) { Member = Member(segments, node, input) };
                case RuntimeInputBindingSource.WorkflowRequest or RuntimeInputBindingSource.WorkflowRequestMember:
                    return RequestRead(binding.WorkflowRequest!.MemberKey, binding.WorkflowRequest.Path, segments, node, input, scope);
                case RuntimeInputBindingSource.ActivityResult or RuntimeInputBindingSource.ActivityResultMember:
                    // Native keeps one result per node, so a read of a result an iteration scoped reads the latest.
                    var result = binding.ActivityResult!;
                    return ResultRead(result.ProducerExecutableNodeId, result.ProjectionKey, segments, node, input);
                case RuntimeInputBindingSource.Expression:
                    return HostExpression(binding, node, input, scope);
                case RuntimeInputBindingSource.SecretRead:
                    throw NativeMappingRefusedException.Binding(node, input, "Secrets are outside release 1 on this host. Type the value in, or use a variable.");
                default:
                    throw NativeMappingRefusedException.Binding(node, input, $"A {binding.Source} binding does not run on this host. Bind the input another way.");
            }
        }

        private Native.HostExpressionBinding HostExpression(RuntimeInputBinding binding, string node, string input, Scope scope)
        {
            var expression = binding.Expression!;
            EnsureExpressionLanguage(expression.Language, node, input, "input");
            if (!StringComparer.Ordinal.Equals(expression.CapabilityProfile, ExpressionCapabilityProfiles.BindingReadonlyV1))
                throw NativeMappingRefusedException.Binding(node, input, $"This host evaluates expressions under {ExpressionCapabilityProfiles.BindingReadonlyV1} only, not {expression.CapabilityProfile}. Use a binding expression.");
            var parameters = new List<Native.HostParameter>();
            foreach (var (name, parameter) in expression.Parameters)
            {
                Native.Binding value = parameter switch
                {
                    LiteralExpressionParameterBinding literal => new Native.LiteralBinding(ToNode(literal.Value)),
                    WorkflowRequestExpressionParameterBinding request => RequestRead(request.MemberKey, request.Path, null, node, input, scope),
                    VariableExpressionParameterBinding variable => new Native.VariableBinding(VariableName(variable.VariableKey, variable.DeclaringScopeNodeId, node, input, scope)),
                    ActivityResultExpressionParameterBinding result => new Native.ResultBinding(result.ProducerNodeId, ResultPath(result.ProducerNodeId, result.ProjectionKey, null, node, input).Path),
                    WorkflowInstanceExpressionParameterBinding { Member: WorkflowInstanceExpressionParameterBinding.Members.InstanceId } => new Native.InstanceBinding(Native.InstanceField.Id),
                    WorkflowInstanceExpressionParameterBinding => new Native.InstanceBinding(Native.InstanceField.CorrelationId),
                    _ => throw NativeMappingRefusedException.Binding(node, input, $"Parameter '{name}' reads its value in a way this host does not support. Remove the parameter."),
                };
                // A parameter's own conversion is applied to the value the expression is given.
                parameters.Add(new Native.HostParameter(name,
                    Converted(value, ConversionOf(expression.ParameterConversionPlans.GetValueOrDefault(name), node, input, $"parameter '{name}'"), node, input, $"parameter '{name}'")!));
            }
            var options = ToNode(expression.Options) as JsonObject;
            // The result type is required: the host's evaluator normalizes the result by the type the reading input expects.
            // An expression with a pinned plan is evaluated as the plan's source type, as the designer's run time does,
            // whether or not the plan changes the value.
            var resultType = binding.ConversionPlan is { } pinned ? pinned.SourceType.Alias : binding.TargetType.Alias;
            return new Native.HostExpressionBinding(expression.Language, expression.Expression, parameters, resultType, options is { Count: > 0 } ? options : null)
            {
                VariableReads = VariableReads(expression.VariableReadFallback, scope),
            };
        }

        private void EnsureExpressionLanguage(string? language, string node, string member, string kind)
        {
            if (string.IsNullOrWhiteSpace(language) || capabilities.SupportsExpressionLanguage?.Invoke(language) == false)
                throw NativeMappingRefusedException.Binding(node, member, $"The host has no portable expression handler for language '{language}' used by {kind} '{member}'.");
        }

        /// <summary>
        /// A read of the run's request: in the workflow, a member of the run's input; inside a GraphActivity's body, the boundary
        /// input whose reference key the member key is.
        /// </summary>
        private Native.VariableBinding RequestRead(string member, string? legacyPath, IReadOnlyList<string>? segments, string node, string input, Scope scope)
        {
            if (legacyPath is not null)
                throw NativeMappingRefusedException.Binding(node, input, "A request read by a legacy path does not run on this host. Select the member instead.");
            if (scope.Graph is { } graph)
            {
                if (!graph.Inputs.Contains(member))
                    throw NativeMappingRefusedException.Binding(node, input, $"The reusable activity '{graph.Node}' declares no input '{member}'. Read one of its inputs.");
                return new Native.VariableBinding(member) { Member = Member(segments, node, input) };
            }
            RequireSegment(member, node, input);
            return new Native.VariableBinding(InputVariable, member) { Member = Member(segments, node, input) };
        }

        /// <summary>
        /// The picked member of a read. A member the value lacks is accepted only by an input that is optional and accepts null
        /// (spec 1215, binding contract section 4).
        /// </summary>
        private Native.MemberRead? Member(IReadOnlyList<string>? segments, string node, string input) =>
            segments is { Count: > 0 } ? new(string.Join('.', segments), AcceptsAbsence(node, input)) : null;

        // The node's pinned contract says; an activity registered with AddActivity pins none, so its registration does. An
        // input neither declares, such as an intrinsic's, needs a value.
        private bool AcceptsAbsence(string node, string input) => executable.NodesById.GetValueOrDefault(node)?.ActivityContract is { } contract
            ? contract.Inputs.GetValueOrDefault(input) is { IsRequired: false, IsNullable: true }
            : registrations?.GetValueOrDefault(node)?.Descriptor.Inputs.Any(declared => declared.Key == input && declared is { Required: false, IsNullable: true }) == true;

        /// <summary>A variable's Native name. Only workflow variables, and inside a GraphActivity's body its own, are mapped.</summary>
        private string VariableName(string key, string declaringScope, string node, string input, Scope scope) =>
            ResolveVariable(key, declaringScope, scope, out var refusal) ?? throw NativeMappingRefusedException.Binding(node, input, refusal!);

        /// <summary>A variable's Native name where a node in <paramref name="scope"/> reads it, or null and why this host does not map the read.</summary>
        private string? ResolveVariable(string key, string declaringScope, Scope scope, out string? refusal)
        {
            refusal = null;
            if (ContainerDeclaration(key, declaringScope, scope) is not null)
                return ContainerName(declaringScope, key);
            // A loop body reads its loop's item or index as a variable the loop declares, and Native's loops declare them under
            // the same names. Native resolves a name innermost first, so the read maps only when its loop is the nearest
            // enclosing one that declares the name.
            if (_types.TryGetValue(declaringScope, out var loop) && IterationNames(declaringScope, loop).Contains(key, StringComparer.Ordinal))
            {
                // While and Do declare no iteration variables, so a read looks through them.
                var nearest = scope.Loops.FirstOrDefault(enclosing => Declares(enclosing.Node, enclosing.Type, key));
                if (nearest.Node == declaringScope) return IterationVariable(loop, declaringScope, key);
                var inside = scope.Loops.Any(enclosing => enclosing.Node == declaringScope);
                if (inside && !Declares(declaringScope, loop, key))
                {
                    // A false written in Object syntax: publication declares the index, Native's loop hides it (spec 1256).
                    refusal = $"Variable '{key}' of loop '{declaringScope}' is read, but that loop hides its index. Turn on its Expose index, or do not read '{key}'.";
                    return null;
                }
                refusal = !inside
                    ? $"Variable '{key}' of loop '{declaringScope}' is read outside that loop's body. Read it inside the loop."
                    : $"Variable '{key}' of loop '{declaringScope}' is read inside loop '{nearest.Node}', which declares '{key}' too, and this host reads the inner one. Copy the outer {key} into a variable before the inner loop, and read that variable.";
                return null;
            }
            if (scope.Graph is { } graph)
            {
                // Placement rewrites the scope of a body's own variable to the placed boundary's id (PlacedReferenceRemapper).
                if ((declaringScope == WorkflowScopeId || declaringScope == LegacyGraphScopeId || declaringScope == graph.Node) &&
                    graph.Variables.TryGetValue(key, out var local))
                {
                    // Native reads a name innermost first, and its loops declare their iteration variables. A body variable of
                    // such a name is not reserved, as a workflow's is, so a read or Set of it inside that loop is refused.
                    if (HidingLoop(local, scope) is not { } hiding) return local;
                    refusal = HiddenBodyVariable(local, graph.Node, hiding);
                    return null;
                }
                refusal = $"Variable '{VariableLabel(key, declaringScope)}' is not a variable of the reusable activity '{graph.Node}', whose body sees only its own. Read one of its inputs or variables.";
                return null;
            }
            // Container-scoped variables (a Sequence's or a Flowchart's own) are refused until their Native form is settled
            // (definitions-on-the-kernel.md, "Outside this path").
            if (declaringScope != WorkflowScopeId)
                refusal = $"Variable '{VariableLabel(key, declaringScope)}' is declared on container '{declaringScope}', and this host maps workflow variables only. Declare the variable on the workflow.";
            else if (!_variables.TryGetValue(key, out var declaration))
                refusal = $"Variable '{key}' is not a workflow variable. Declare it on the workflow, or read another variable.";
            else if (declaration.Policy.Lifecycle == DurableValueLifecycle.None)
                refusal = $"Variable '{declaration.Name}' is transient, which this host does not keep. Make the variable persistent.";
            else
                return NativeName(declaration.Name);
            return null;
        }

        private static string IterationVariable(Type loop, string owner, string key) =>
            loop == typeof(Native.HostedComposite) ? IterationVariableNames.Store(owner, key) : key;

        /// <summary>The nearest loop around a node that declares <paramref name="name"/> as an iteration variable on this host, if any.</summary>
        private string? HidingLoop(string name, Scope scope) => scope.Loops.FirstOrDefault(enclosing => Declares(enclosing.Node, enclosing.Type, name)).Node;

        /// <summary>Whether a loop declares <paramref name="name"/> for its body: a ForEach that hides its index declares no currentIndex (spec 1256).</summary>
        private bool Declares(string loop, Type type, string name)
        {
            if (type != typeof(Native.HostedComposite))
                return Native.PrototypeCompositeShape.Definition(type)?.IterationValues.Any(value => value.Name == name &&
                    (value.HideWhenFalse is not { } input || !HasFalseLiteral(loop, input))) == true;
            var published = ReadIterationValues(loop);
            return published.Names.Contains(name, StringComparer.Ordinal) && !published.Hidden.Contains(name);
        }

        private IReadOnlyList<string> IterationNames(string node, Type type) => type == typeof(Native.HostedComposite)
            ? ReadIterationValues(node).Names
            : Native.PrototypeCompositeShape.Definition(type)?.IterationValues.Select(value => value.Name).ToArray() ?? [];

        private PublishedIterationValues ReadIterationValues(string node)
        {
            if (_registeredIterations.TryGetValue(node, out var published)) return published;
            IReadOnlyList<string> names;
            try
            {
                names = DeclarationProjector.ProjectIterationValues(executable.NodesById[node]);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                throw NativeMappingRefusedException.Activity(node,
                    "The composite's published iteration declarations cannot be read. Republish the workflow.");
            }
            var visibility = ReadCompositeCompatibility(registrations![node])?.IterationVisibilityRules(names) ?? [];
            var hidden = visibility
                .Where(rule => HasFalseLiteral(node, rule.Input))
                .Select(rule => rule.Name).ToHashSet(StringComparer.Ordinal);
            published = new(names, hidden);
            _registeredIterations.Add(node, published);
            return published;
        }

        private static string HiddenBodyVariable(string name, string graph, string loop) =>
            $"Variable '{name}' of the reusable activity '{graph}' is used inside loop '{loop}', which declares '{name}' on this host, and this host would use the loop's. Rename the variable.";

        /// <summary>
        /// What an expression may read by a computed name (spec 1222 FR-008): each candidate publication reported, with the
        /// Native variable that serves it. A candidate this host does not map (a transient variable, FR-017, or a
        /// container's own) keeps its refusal instead, and faults the node only if the script reads it: a workflow whose
        /// script never reads it runs. Null for an expression without the marker, which pays nothing for the lookup (FR-013).
        /// <para>
        /// A marker without candidates is what placement gives a script in a reusable activity's body, whose reads
        /// publication does not resolve (ActivityTemplatePlacer.MarkScriptReads): every read it makes, named or computed,
        /// is served from the variables visible to the node. So such a marker maps to all of them: the iteration
        /// variables of the loops around the node, then the body's own variables, or the workflow's outside a body.
        /// A ForEach whose ExposeIndex is the literal false declares no currentIndex, at publication and in Native alike
        /// (spec 1256). So that loop's index is not listed, and a variable of the same name further out is read instead.
        /// </para>
        /// </summary>
        private IReadOnlyList<Native.HostVariableRead>? VariableReads(VariableReadFallback? fallback, Scope scope)
        {
            if (fallback is null) return null;
            var reads = new List<Native.HostVariableRead>();
            // The nearest scope comes first, so the first of a name is the one a script reads.
            void Add(string name, string? variable, string? refusal)
            {
                if (!reads.Any(read => StringComparer.Ordinal.Equals(read.Name, name))) reads.Add(new(name, variable, refusal));
            }

            foreach (var candidate in fallback.Candidates)
                Add(candidate.Name, ResolveVariable(candidate.VariableKey, candidate.DeclaringScopeNodeId, scope, out var refusal), refusal);
            if (fallback.Candidates.Count > 0) return reads;

            // A loop that hides its index contributes none, so a name further out is read in its place, as Native reads it.
            foreach (var owner in scope.ScopeOrder)
            {
                if (scope.Loops.FirstOrDefault(loop => loop.Node == owner).Type is { } type)
                    foreach (var name in IterationNames(owner, type).Where(name => Declares(owner, type, name)))
                        Add(name, IterationVariable(type, owner, name), null);
                if (scope.Containers.FirstOrDefault(container => container.Node == owner) is { } container)
                    foreach (var declaration in container.Variables.Values.OrderBy(variable => variable.Name, StringComparer.Ordinal))
                        Add(declaration.Name, ContainerName(owner, declaration.VariableKey), null);
            }
            if (scope.Graph is { } graph)
                foreach (var name in graph.Variables.Values.Order(StringComparer.Ordinal)) Add(name, name, null);
            else
                // A workflow variable never shares a Native name with a loop's index (NativeName), so none is hidden.
                foreach (var (key, declaration) in _variables.OrderBy(variable => variable.Value.Name, StringComparer.Ordinal))
                    Add(declaration.Name, ResolveVariable(key, WorkflowScopeId, scope, out var refusal), refusal);
            return reads;
        }

        internal bool HasFalseLiteral(string node, string key) =>
            executable.NodesById.GetValueOrDefault(node)?.InputBindings.GetValueOrDefault(key) is
                { Source: RuntimeInputBindingSource.Literal, Literal: { Presence: ValuePresence.Present, InlineValue: { } value } } &&
            (value.ValueKind == JsonValueKind.False ||
             value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString()?.Trim(), out var exposed) && !exposed);

        /// <summary>A variable's name from its declaration, where the mapper knows it, else its reference key.</summary>
        private string VariableLabel(string key, string declaringScope) =>
            declaringScope == WorkflowScopeId && _variables.TryGetValue(key, out var declaration) ? declaration.Name
            : _mappedContainerLabels.GetValueOrDefault(ContainerName(declaringScope, key), key);

        private Native.Binding ResultRead(string producer, string projection, IReadOnlyList<string>? segments, string node, string input)
        {
            if (segments is { Count: > 0 } && _types.GetValueOrDefault(producer) == typeof(Native.RegisteredLeaf) &&
                registrations?.GetValueOrDefault(producer) is { } registered &&
                LegacyActivitySource.BridgeFor(registered)?.Declaration?.LowercaseResultMapKeys is { Count: > 0 } maps)
            {
                var (path, _) = ResultPath(producer, projection, null, node, input);
                List<string> parts = string.IsNullOrEmpty(path) ? [] : [.. path.Split('.')];
                var memberStart = parts.Count;
                var containsDottedKey = false;
                foreach (var segment in segments)
                {
                    if (maps.Contains(string.Join('.', parts), StringComparer.Ordinal) && segment.Length > 0)
                    {
                        parts.Add(segment.ToLowerInvariant());
                        containsDottedKey |= segment.Contains('.', StringComparison.Ordinal);
                    }
                    else
                    {
                        RequireSegment(segment, node, input);
                        parts.Add(segment);
                    }
                }

                // Preserve exact map keys that the owning module declares, including keys containing a dot.
                return containsDottedKey
                    ? new Native.SegmentedResultBinding(producer, parts)
                    : new Native.ResultBinding(producer, path) { Member = Member(parts.Skip(memberStart).ToArray(), node, input) };
            }

            var (projectionPath, picked) = ResultPath(producer, projection, segments, node, input);
            return new Native.ResultBinding(producer, projectionPath) { Member = Member(picked, node, input) };
        }

        /// <summary>The Native path of a producer's result projection, and apart from it the member names a member read selects, as the kernel stores them.</summary>
        private (string Path, IReadOnlyList<string>? Picked) ResultPath(string producer, string projection, IReadOnlyList<string>? segments, string node, string input)
        {
            if (!_types.TryGetValue(producer, out var type))
                throw NativeMappingRefusedException.Binding(node, input, $"The result of '{producer}', which is not a node of this workflow, is read. Read the result of one of its activities.");
            if (type == typeof(Native.RegisteredLeaf) && executable.NodesById[producer].ActivityContract is { } activityContract)
            {
                // The host answers an installed activity's result as its contract serializes it, so a projection reads at the
                // contract's path, and the whole result at the root.
                var projections = activityContract.Result.Projections;
                // "$" is the result itself, as the contract's projector and the CLR shape read it.
                var path = projection == WholeResult ? ""
                    : projections.TryGetValue(projection, out var declared) ? declared.Path == "$" ? "" : declared.Path
                    : throw NativeMappingRefusedException.Binding(node, input,
                        $"The activity '{producer}' has no result '{projection}'. Read one of its results: {string.Join(", ", projections.Keys.Order(StringComparer.Ordinal))}.");
                foreach (var segment in segments ?? []) RequireSegment(segment, node, input);
                return (path, segments);
            }
            if (type == typeof(Native.HostedComposite) || type == typeof(Native.RegisteredLeaf))
            {
                // An installed composite's result is what it completes with, read at its registration's output paths.
                var outputs = registrations![producer].Descriptor.Outputs;
                var path = projection == WholeResult ? ""
                    : outputs.FirstOrDefault(output => output.Key == projection) is { } declared ? declared.Path is null or "$" ? "" : declared.Path
                    : throw NativeMappingRefusedException.Binding(node, input,
                        $"The activity '{producer}' has no result '{projection}'. Read one of its results: {string.Join(", ", outputs.Select(output => output.Key).Order(StringComparer.Ordinal))}.");
                foreach (var segment in segments ?? []) RequireSegment(segment, node, input);
                return (path, segments);
            }
            // The graph boundary exposes its own outputs by reference key.
            if (type == typeof(Native.GraphActivity))
            {
                if (projection == WholeResult)
                    return ("", segments is { Count: > 0 } ? segments : null);
                RequireSegment(projection, node, input);
                return (projection, segments);
            }
            var prototype = PrototypeShape(type, producer)
                ?? throw new InvalidOperationException($"No activity shape for {type.Name}.");
            if (prototype.MapResult(producer, projection, segments, node, input) is { } mapped)
                return mapped;
            throw NativeMappingRefusedException.Binding(node, input, $"{type.Name} '{producer}' has no result '{projection}' on this host. Read another of its results, or remove this read.");
        }

        /// <summary>
        /// The Native conversion of a plan publication pinned (spec 1228), with the plan's limits; null for a plan that
        /// changes no value (identity, a nullable target of the same type). The Native model applies it where the input
        /// is read or the capture is written. A plan this host cannot
        /// apply as the designer's run time does is refused, naming the operation: a profile other than
        /// <c>elsa.json</c> and <c>elsa.json-string</c> (so <c>elsa.xml</c>), <c>elsa.json</c> into a type other than
        /// Any, JsonObject, JsonArray, Boolean, String or a number, which needs the host's type registry, and a plan whose source
        /// and target are not the ones its operation converts.
        /// </summary>
        private static Native.Conversion? ConversionOf(ValueConversionPlan? plan, string node, string input, string? part = null)
        {
            if (plan is null) return null;
            var (source, target, representation) = (plan.SourceType, plan.TargetType, plan.SourceRepresentation);
            var name = plan.Profile is { } profile ? $"{profile.Id}@{profile.Version}" : plan.Operation.ToString();
            NativeMappingRefusedException Refuse(string why) => NativeMappingRefusedException.Binding(node, input,
                $"This host applies no {name} conversion{(part is null ? "" : $" for {part}")} from {Describe(source)} to {Describe(target)}: {why}. Remove the conversion, or read a value of the input's type.");
            Native.Conversion Limited(Native.Conversion conversion) =>
                conversion with { MaxDepth = plan.Limits.MaxDepth, MaxItems = plan.Limits.MaxCollectionItems, MaxBytes = plan.Limits.MaxPayloadBytes };

            if (plan.Limits.MaxDepth > Native.Conversions.MaxPinnedDepth && plan.Operation is not (ValueConversionOperation.Identity or ValueConversionOperation.NullableCompatibility or ValueConversionOperation.NumericWidening))
                throw Refuse($"it pins a depth of {plan.Limits.MaxDepth}, and this host converts values up to {Native.Conversions.MaxPinnedDepth} levels deep");
            if (representation is ValueRepresentation.TransientResource or ValueRepresentation.DurableReference &&
                plan.Operation is not (ValueConversionOperation.Identity or ValueConversionOperation.NullableCompatibility))
                throw Refuse($"a {representation} value is not converted");
            if (representation == ValueRepresentation.FormattedContent &&
                plan.Operation is not (ValueConversionOperation.Identity or ValueConversionOperation.NullableCompatibility or ValueConversionOperation.Profile))
                throw Refuse("formatted content is converted by a profile only");
            switch (plan.Operation)
            {
                case ValueConversionOperation.Identity:
                    return null;
                case ValueConversionOperation.NullableCompatibility:
                    return ValueConversionCompatibility.IsNullableCompatibility(source, target) ? null : throw Refuse("the target is not the nullable form of the source");
                case ValueConversionOperation.NumericWidening:
                    return ValueConversionCompatibility.IsSafeNumericWidening(source, target)
                        ? Limited(new(Native.ConversionKind.Number))
                        : throw Refuse("the target does not hold every value of the source");
                case ValueConversionOperation.NumericToString:
                    return ValueConversionCompatibility.CanFormatNumericAsString(source, representation, target)
                        ? Limited(new(Native.ConversionKind.NumberToText))
                        : throw Refuse("only a Double is written as text, into a String");
                case ValueConversionOperation.RecursiveCollection:
                    return ValueConversionCompatibility.CanRecursivelyWidenCollection(source, target)
                        ? Limited(new(Native.ConversionKind.Collection) { NumericElements = ValueConversionCompatibility.CanSafelyWidenElement(source, target) })
                        : throw Refuse("the target's elements do not hold every element of the source");
                case ValueConversionOperation.CanonicalAny:
                    return ValueConversionCompatibility.IsCanonicalAnyTarget(target) ? Limited(new(Native.ConversionKind.Canonical)) : throw Refuse("the target is not Any");
                case ValueConversionOperation.Profile when plan.Profile is { Id: "elsa.json-string", Version: "1" }:
                    return representation is ValueRepresentation.TypedValue or ValueRepresentation.StructuredValue && ValueConversionCompatibility.IsPlainString(target)
                        ? Limited(new(Native.ConversionKind.JsonText))
                        : throw Refuse("JSON text is written from a typed or structured value, into a String");
                case ValueConversionOperation.Profile when plan.Profile is { Id: "elsa.json", Version: "1" }:
                    if (representation is not (ValueRepresentation.FormattedContent or ValueRepresentation.StructuredValue))
                        throw Refuse("JSON is read from formatted content or a structured value");
                    var json = new Native.Conversion(Native.ConversionKind.Json) { Formatted = representation == ValueRepresentation.FormattedContent };
                    if (ValueConversionCompatibility.IsCanonicalAnyTarget(target)) return Limited(json);
                    if (ValueConversionCompatibility.IsShapedJsonTarget(target))
                        return Limited(json with { Shape = TypeAliasConvention.JsonShapeOf(target.Alias, target.CollectionKind) == DeclaredJsonShape.Object ? Native.JsonShape.Object : Native.JsonShape.Array });
                    var scalar = ValueConversionCompatibility.NormalizeAlias(target.Alias);
                    if (target.CollectionKind == CollectionKind.Single && target.Schema is null && Native.Conversions.Scalars.Contains(scalar))
                        return Limited(json with { Shape = Native.JsonShape.Scalar, Scalar = scalar });
                    throw Refuse("this host reads JSON into Any, JsonObject, JsonArray, Boolean, String or a number only");
                default:
                    throw Refuse("this host does not know the conversion");
            }

            static string Describe(ValueTypeDescriptor type) => type.CollectionKind == CollectionKind.Single ? type.Alias : $"{type.CollectionKind} of {type.Alias}";
        }

        private static IReadOnlyList<string>? Segments(RuntimeReadSelection? selection, string node, string input)
        {
            if (selection is null) return null;
            foreach (var segment in selection.Segments) RequireSegment(segment, node, input);
            return selection.Segments;
        }

        // A Native path splits on '.', so a member whose name holds a dot, or is empty, cannot be named in one.
        private static void RequireSegment(string segment, string node, string input)
        {
            if (segment.Length == 0 || segment.Contains('.', StringComparison.Ordinal))
                throw NativeMappingRefusedException.Binding(node, input, $"The member '{segment}' cannot be named on this host, whose paths split on '.'. Read the whole value and select the member in an expression.");
        }

        internal static Native.Node Slotted(Native.Node node, string slot)
        {
            node.Slot = slot;
            return node;
        }

        internal static T Read<T>(ExecutableNode node, string label, string kind, string version) =>
            ExecutableStructureReader.ReadStructure<T>(node, label, kind, version, (message, _) => NativeMappingRefusedException.Activity(node.ExecutableNodeId, message));

        private static JsonNode? ToNode(JsonElement value) => value.ValueKind is JsonValueKind.Undefined ? null : JsonNode.Parse(value.GetRawText());
    }

    /// <summary>A node's children across its slots, each to be placed by its structure exactly once.</summary>
    private sealed class Children
    {
        private readonly ExecutableNode _parent;
        private readonly Dictionary<string, ExecutableNode> _byId = new(StringComparer.Ordinal);
        private readonly HashSet<string> _placed = new(StringComparer.Ordinal);

        public Children(ExecutableNode parent)
        {
            _parent = parent;
            foreach (var child in parent.ChildSlots.SelectMany(slot => slot.Activities))
                if (!_byId.TryAdd(child.ExecutableNodeId, child))
                    throw NativeMappingRefusedException.Activity(parent.ExecutableNodeId, $"Child '{child.ExecutableNodeId}' is in two slots. Publish the workflow again.");
        }

        public IEnumerable<string> InSlot(string slot) =>
            _parent.ChildSlots.Where(s => s.Name == slot).SelectMany(s => s.Activities).Select(child => child.ExecutableNodeId);

        public ExecutableNode Take(string id)
        {
            if (!_byId.TryGetValue(id, out var child))
                throw NativeMappingRefusedException.Activity(_parent.ExecutableNodeId, $"The structure names child '{id}', which no slot carries. Publish the workflow again.");
            if (!_placed.Add(id))
                throw NativeMappingRefusedException.Activity(_parent.ExecutableNodeId, $"The structure places child '{id}' twice. Publish the workflow again.");
            return child;
        }

        public void RequireAllPlaced()
        {
            if (_byId.Keys.FirstOrDefault(id => !_placed.Contains(id)) is { } stray)
                throw NativeMappingRefusedException.Activity(_parent.ExecutableNodeId, $"Child '{stray}' has no place in a {_parent.ActivityType} on this host. Remove the child.");
        }
    }

    // ---- the compiled structure payloads, as the activity modules write them --------------------------------------


    private sealed record GraphDescriptor(
        string? EntryNodeId,
        string? EntryOccurrenceId,
        IReadOnlyList<GraphInputPayload>? Inputs,
        IReadOnlyList<GraphVariablePayload>? Variables,
        IReadOnlyList<GraphOutputPayload>? Outputs,
        IReadOnlyList<GraphOutputMappingPayload>? OutputMappings,
        IReadOnlyList<string>? RequiredInputReferenceKeys,
        IReadOnlyList<string>? RequiredOutputReferenceKeys,
        IReadOnlyList<GraphOutcomeMappingPayload>? OutcomeMappings,
        IReadOnlyList<GraphCompleteOutcomePayload>? CompleteOutcomes);
    private sealed record GraphInputPayload(string ReferenceKey, string? StorageDriverKey, GraphExpressionPayload? Default, JsonElement Type, string? Name);
    private sealed record GraphVariablePayload(string ReferenceKey, string Name, string? StorageDriverKey, GraphExpressionPayload? InitialValue);
    private sealed record GraphOutputPayload(string ReferenceKey, string? StorageDriverKey, JsonElement Type);
    private sealed record GraphOutputMappingPayload(string OutputReferenceKey, GraphExpressionPayload Source);
    private sealed record GraphOutcomeMappingPayload(string SourceOutcomeName, string BoundaryOutcomeName);
    private sealed record GraphCompleteOutcomePayload(string ReferenceKey, string BoundaryOutcomeName);
    private sealed record GraphExpressionPayload(string Syntax, JsonElement Value);
}
