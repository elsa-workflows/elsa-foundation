using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Contracts = Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Projects modules' older CLR declarations into the activity registry.</summary>
internal sealed class LegacyActivitySource : Contracts.IActivitySource
{
    private static readonly ConditionalWeakTable<Contracts.ActivityRegistration, LegacyActivityBridge> Bridges = new();
    private static readonly ConditionalWeakTable<Contracts.ActivityRegistration, CompositeCompatibility> ClassCompatibility = new();

    internal static Contracts.ActivityRegistration Register(Contracts.ActivityRegistration registration, Type activityType,
        RuntimeActivityRegistration? declaration = null, Func<IRuntimeActivityCapabilities, string?>? runAvailability = null)
    {
        var composite = typeof(Contracts.CompositeActivity).IsAssignableFrom(activityType)
            ? new CompositeCompatibility(activityType)
            : null;
        Bridges.Add(registration, new(activityType, declaration, runAvailability, composite));
        return registration;
    }

    internal static LegacyActivityBridge? BridgeFor(Contracts.ActivityRegistration registration) => Bridges.TryGetValue(registration, out var bridge) ? bridge : null;

    internal sealed record LegacyActivityBridge(Type ActivityType, RuntimeActivityRegistration? Declaration,
        Func<IRuntimeActivityCapabilities, string?>? RunAvailability, CompositeCompatibility? Composite);

    internal static string? RefusalForRun(Contracts.ActivityRegistration registration, KernelHostCapabilities capabilities) =>
        BridgeFor(registration)?.RunAvailability is { } availability ? availability(capabilities) : registration.Unavailable;

    internal static CompositeCompatibility? CompositeFor(Contracts.ActivityRegistration registration)
    {
        if (BridgeFor(registration)?.Composite is { } legacy) return legacy;

        // Only the exact class selected for a composite may disclose how it reads older material.
        if (registration is not
            {
                FactoryBindsDeclaredImplementation: true,
                ImplementationType: { } implementation,
                Descriptor.Kind: Contracts.ActivityKind.Composite
            } ||
            registration.BindingImplementationType != implementation || !typeof(Contracts.CompositeActivity).IsAssignableFrom(implementation))
            return null;

        return ClassCompatibility.GetValue(registration, static entry => new CompositeCompatibility(entry.ImplementationType!));
    }

    // Keep the module's declarations about older compiled material with the installed registration.
    internal sealed class CompositeCompatibility(Type activityType)
    {
        public string? PersistedFrameType { get; } = Contracts.CompositeStructureCompatibility.LegacyFrameType(activityType);
        public bool ReadsPayloadDeclarations { get; } = Contracts.CompositeStructureCompatibility.ReadsPayloadDeclarations(activityType);

        public bool ReadsVersion(string version) => Contracts.CompositeStructureCompatibility.ReadsVersion(activityType, version);

        // Older artifacts can list an iteration value whose module disabled it in the compiled input.
        public IEnumerable<(string Name, string Input)> IterationVisibilityRules(IReadOnlyList<string> names)
        {
            foreach (var name in names)
                if (Contracts.CompositeStructureCompatibility.HiddenIterationInput(activityType, name) is { } input)
                    yield return (name, input);
        }
    }

    private readonly RuntimeActivityRegistration[] _declarations;
    private readonly IServiceProvider _services;
    private readonly Lazy<Contracts.ActivityRegistration[]> _registrations;

    public LegacyActivitySource(IEnumerable<RuntimeActivityRegistration> declarations, IServiceProvider services)
    {
        _declarations = declarations.ToArray();
        _services = services;
        _registrations = new(() => Read(services.GetService<IRuntimeActivityCapabilities>() ?? KernelHostCapabilities.All).ToArray());
    }

    public IEnumerable<Contracts.ActivityRegistration> Activities() => _registrations.Value;

    private IEnumerable<Contracts.ActivityRegistration> Read(IRuntimeActivityCapabilities capabilities) =>
        _declarations.Select(declaration => Registration(declaration, _services, capabilities));

    private static Contracts.ActivityRegistration Registration(RuntimeActivityRegistration declaration, IServiceProvider services,
        IRuntimeActivityCapabilities capabilities)
    {
        var type = declaration.ActivityType;
        var activity = type.GetCustomAttribute<ActivityAttribute>(inherit: false);
        var key = activity?.Type ??
            throw new InvalidOperationException($"Activity class '{type.FullName}' must declare an activity key.");
        var version = ActivityTypeMetadata.GetRegisteredVersion(type);
        var result = ActivityTypeMetadata.GetAtomicResultType(type);
        var structure = type.GetCustomAttribute<ActivityStructureAttribute>();
        var slots = type.GetCustomAttributes<ActivityChildSlotAttribute>().Select(slot =>
            new Contracts.ActivitySlotDescriptor(slot.Name, slot.Cardinality, slot.Property, slot.DisplayName)
            {
                CollectionProperty = slot.CollectionProperty, ChildProperty = slot.ChildProperty, LabelProperty = slot.LabelProperty,
                SlotNameTemplate = slot.SlotNameTemplate, ItemIdProperty = slot.ItemIdProperty, ConditionProperty = slot.ConditionProperty
            }).ToArray();
        var trigger = ActivityTypeMetadata.IsTrigger(type);
        var kind = typeof(Contracts.IActivity).IsAssignableFrom(type) ? Contracts.ActivityKind.Leaf :
            structure is not null || typeof(IRuntimeStructuralActivity).IsAssignableFrom(type) ? Contracts.ActivityKind.Composite :
            trigger || typeof(IStatefulActivity).IsAssignableFrom(type) || typeof(Contracts.IStatefulActivity).IsAssignableFrom(type) ? Contracts.ActivityKind.Waiting : Contracts.ActivityKind.Leaf;
        var outcomes = type.GetCustomAttributes<ActivityOutcomeAttribute>().Select(outcome => outcome.Key).ToArray();
        var valueOutcomes = type.GetCustomAttribute<ActivityValueOutcomesAttribute>();
        var palette = type.GetCustomAttribute<ActivityPaletteAttribute>();
        var background = ReadBackground(type);
        var backgroundRefusal = Kernel.Native.RetiredBackgroundDeclaration.Refusal(type);
        // A module may retain an older authored descriptor while supplying its registered callback explicitly.
        if (background is not null && backgroundRefusal is null &&
            services.GetService<IServiceProviderIsKeyedService>()?.IsKeyedService(typeof(ObjectFactory<Contracts.IActivity>), type) != true)
            backgroundRefusal = $"Activity '{key}' requires a registered background callback. {Kernel.Native.RetiredBackgroundDeclaration.Migration}";
        var secretRefusals = type.GetCustomAttributes<RefusesSecretBindingAttribute>()
            .ToDictionary(refusal => refusal.InputKey, refusal => (Contracts.SecretBindingRefusalReason)refusal.Reason, StringComparer.Ordinal);
        var descriptor = new Contracts.ActivityDescriptor(key, version, kind,
            type.GetProperties(BindingFlags.Instance | BindingFlags.Public).Select(property => ReadInput(property, secretRefusals)).OfType<Contracts.ActivityInputDescriptor>().ToArray(),
            result?.GetProperties(BindingFlags.Instance | BindingFlags.Public).Select(ReadOutput).OfType<Contracts.ActivityOutputDescriptor>().ToArray() ?? [],
            outcomes, slots,
            structure is null ? null : new(structure.Kind, structure.SchemaVersion, structure.Mode, structure.SupportsScopedVariables),
            trigger, type.GetCustomAttribute<ActivitySideEffectProfileAttribute>()?.Profile == SideEffectProfile.ReplaySafe
                ? Contracts.SideEffectProfile.ReplaySafe
                : Contracts.SideEffectProfile.External,
            type.IsDefined(typeof(Contracts.EffectFreeAttribute), inherit: false),
            type.IsDefined(typeof(Contracts.WaitsOnTimerOnlyAttribute), inherit: false),
            backgroundRefusal is null ? background : null, new(type.Name, Icon: activity.Icon)
            {
                IsDiscoverable = activity.IsDiscoverable,
                Palette = palette is null ? null : new(palette.ContainerModes ?? [], palette.SlotIds ?? [],
                    palette.AncestorActivityTypes ?? [], palette.ResourceKinds ?? [], palette.Description)
            })
        {
            Result = result is null ? null : ReadResult(result),
            ValueOutcomes = valueOutcomes is null ? null : new(valueOutcomes.InputKey, valueOutcomes.UnmatchedOutcome)
            {
                SelectsOnEveryCompletion = valueOutcomes.SelectsOnEveryCompletion
            },
            AccessesWorkflowState = AccessesWorkflowStateAttribute.IsDeclaredBy(type)
        };

        var create = new Lazy<ObjectFactory>(() => ActivatorUtilities.CreateFactory(type, Type.EmptyTypes));
        // A module may retain an older authored descriptor while declaring the exact class its factory creates.
        var execution = services.GetKeyedService<Contracts.ActivityRegistrationOptions>(type);
        var invocationType = execution?.InvocationType;
        var fixedRefusal = backgroundRefusal ?? declaration.Unavailable?.Invoke(services) ??
            (invocationType is null ? null : RegisteredLeafInvocation.AdapterBindingRefusal(type, invocationType));
        var implementationRefusal = fixedRefusal is null && !typeof(Contracts.IActivityImplementation).IsAssignableFrom(type)
            ? RegisteredLeafInvocation.Refusal(type)
            : null;
        Func<IRuntimeActivityCapabilities, string?>? runAvailability =
            fixedRefusal is null && declaration.Availability is { } availability
                ? selected => availability(selected) ?? implementationRefusal
                : null;
        var refusal = runAvailability is null ? fixedRefusal ?? implementationRefusal : runAvailability(capabilities);
        var keyedDeclarations = services.GetService<IServiceProviderIsKeyedService>();
        var hasOpaqueFactory = keyedDeclarations?.IsKeyedService(typeof(ObjectFactory<Contracts.IActivity>), type) != false ||
            kind == Contracts.ActivityKind.Waiting &&
            keyedDeclarations.IsKeyedService(typeof(ObjectFactory<Contracts.IStatefulActivity>), type);
        var registration = new Contracts.ActivityRegistration(type, descriptor, Activate, refusal, declaration.KeyPrefix, hasOpaqueFactory, invocationType)
        {
            BeforeExecution = execution?.BeforeExecution,
            UsesInvocationIdentity = execution?.UsesInvocationIdentity == true,
            UsesInvocationVariables = execution?.UsesInvocationVariables == true
        };
        return Register(registration, type, declaration, runAvailability);

        // Resolve the adapter factory by declaration type, then invoke it with the activity's service provider.
        // Keyed service activation itself would use the module scope and miss invocation-only services.
        Contracts.IActivityImplementation Activate(IServiceProvider scope)
        {
            var keyed = scope as IKeyedServiceProvider;
            if (keyed?.GetKeyedService(typeof(ObjectFactory<Contracts.IActivity>), type) is ObjectFactory<Contracts.IActivity> factory)
                return factory(scope, null);
            if (kind == Contracts.ActivityKind.Waiting &&
                keyed?.GetKeyedService(typeof(ObjectFactory<Contracts.IStatefulActivity>), type) is ObjectFactory<Contracts.IStatefulActivity> waitingFactory)
                return waitingFactory(scope, null);

            var activity = (IActivity)create.Value(scope, null);
            return activity as Contracts.IActivityImplementation ?? new LegacyImplementation(activity);
        }
    }

    // Spec 1263: ADR 0101's background trait, which an installed activity declares on its class; null when it does not.
    private static Contracts.BackgroundPlacement? ReadBackground(Type type)
    {
        if (type.GetCustomAttribute<Contracts.BackgroundAttribute>() is { } background)
            return new(TimeoutInputKey(type, background.TimeoutInput), background.DefaultTimeoutMilliseconds, background.TimeoutOutcome);
        return null;
    }

    // TimeoutInput names the input's contract key, or the property that declares it (as nameof gives it): a property name
    // is read as that property's key, so the deadline reads the input the run binds.
    private static string? TimeoutInputKey(Type type, string? name) =>
        name is not null && type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public) is { } property &&
        RegisteredLeafInvocation.FindAttribute(property) is { } input
            ? input.Key ?? property.Name
            : name;

    private static Contracts.ActivityInputDescriptor? ReadInput(PropertyInfo property,
        IReadOnlyDictionary<string, Contracts.SecretBindingRefusalReason> secretRefusals)
    {
        if (RegisteredLeafInvocation.FindAttribute(property) is not { } input)
            return null;

        var type = TypeReferenceFactory.FromClrType(property.PropertyType, TypeAliasConvention.CanonicalAlias);
        var key = input.Key ?? property.Name;
        return new(key, type.Alias,
            HasRequired(property), input.IsSensitive || input.IsCredential, input.IsCredential,
            ConnectionType: property.GetCustomAttribute<ActivityConnectionAttribute>()?.ConnectionType)
        {
            CollectionKind = type.CollectionKind.ToString(), DisplayName = input.DisplayName ?? property.Name, Description = input.Description, Category = input.Category, Order = input.Order,
            IsNullable = IsNullable(property),
            OmitNullLiteral = property.GetCustomAttribute<Contracts.ActivityInputAttribute>()?.OmitNullLiteral == true,
            WorkflowReference = property.GetCustomAttribute<Contracts.ActivityInputAttribute>()?.WorkflowReference == true,
            DefaultValue = ReadDefault(property.PropertyType, input.DefaultValue), DefaultSyntax = input.DefaultSyntax, UIHint = input.UIHint,
            Tier = Enum.IsDefined(input.Tier) ? (Contracts.InputTier)input.Tier : null,
            SecretBindingRefusal = secretRefusals.TryGetValue(key, out var refusal) ? refusal : null,
            Options = (input.Options ?? []).Select(option => new Contracts.ActivityInputOptionDescriptor(option,
                    JsonSerializer.SerializeToElement(option)))
                .Concat(property.GetCustomAttributes<ActivityInputOptionAttribute>().Select(option =>
                    new Contracts.ActivityInputOptionDescriptor(option.Label, JsonSerializer.SerializeToElement(option.Value))))
                .ToArray(),
            OptionsProvider = input.OptionsProvider, OptionsProviderDependencies = input.OptionsProviderDependencies ?? []
        };
    }

    private static bool HasRequired(PropertyInfo property)
    {
        for (var type = property.DeclaringType; type is not null; type = type.BaseType)
        {
            var declared = type.GetProperty(property.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (declared?.IsDefined(typeof(RequiredAttribute)) == true || declared?.IsDefined(typeof(RequiredMemberAttribute)) == true)
                return true;
        }
        return false;
    }

    private static bool IsNullable(PropertyInfo property) => property.PropertyType.IsValueType
        ? Nullable.GetUnderlyingType(property.PropertyType) is not null
        : new NullabilityInfoContext().Create(property).WriteState is not NullabilityState.NotNull;

    private static JsonElement? ReadDefault(Type type, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (type != typeof(string))
        {
            try { return JsonSerializer.Deserialize<JsonElement>(value); }
            catch (JsonException) { }
        }
        return JsonSerializer.SerializeToElement(value);
    }

    private static Contracts.ActivityOutputDescriptor? ReadOutput(PropertyInfo property)
    {
        if (property.GetCustomAttribute<OutputAttribute>() is not { } output)
            return null;

        var type = TypeReferenceFactory.FromClrType(property.PropertyType, TypeAliasConvention.CanonicalAlias);
        return new(output.Key ?? property.Name, type.Alias, output.Path ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name),
            output.IsRequired, output.HasSourceRepresentation ? output.SourceRepresentation : null)
        {
            CollectionKind = type.CollectionKind.ToString(), DisplayName = output.DisplayName ?? property.Name, Description = output.Description,
            IsNullable = IsNullable(property)
        };
    }

    private static Contracts.ActivityResultDescriptor ReadResult(Type result)
    {
        var type = TypeReferenceFactory.FromClrType(result, TypeAliasConvention.CanonicalAlias);
        return new(type.Alias, type.CollectionKind.ToString());
    }

    internal sealed record LegacyImplementation(IActivity Activity) : Contracts.IActivityImplementation;
}
