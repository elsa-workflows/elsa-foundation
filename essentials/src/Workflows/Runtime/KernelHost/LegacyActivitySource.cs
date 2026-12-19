extern alias PublicationValues;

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
using RuntimeVariableDeclarationProjector = PublicationValues::Elsa.Workflows.Runtime.Services.Values.RuntimeVariableDeclarationProjector;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Projects declarations from modules whose callbacks are still executed by the transitional runtime.</summary>
internal sealed class LegacyActivitySource : Contracts.IActivitySource
{
    private static readonly ConditionalWeakTable<Contracts.ActivityRegistration, LegacyActivityBridge> Bridges = new();

    internal static Contracts.ActivityRegistration Register(Contracts.ActivityRegistration registration, Type activityType,
        RuntimeActivityRegistration? declaration = null, IPrototypeExecutableShape? prototypeShape = null)
    {
        Bridges.Add(registration, new(activityType, declaration, prototypeShape));
        return registration;
    }

    internal static LegacyActivityBridge? BridgeFor(Contracts.ActivityRegistration registration) => Bridges.TryGetValue(registration, out var bridge) ? bridge : null;

    internal sealed record LegacyActivityBridge(Type ActivityType, RuntimeActivityRegistration? Declaration,
        IPrototypeExecutableShape? PrototypeShape);

    private static readonly RuntimeVariableDeclarationProjector DeclarationProjector = new();

    internal static IReadOnlyDictionary<string, RuntimeVariableDeclaration>? ScopeDeclarations(
        Contracts.ActivityRegistration registration, ExecutableNode source)
    {
        if (registration.Descriptor.Structure?.SupportsScopedVariables != true) return null;
        try
        {
            if (source.Structure?.ScopeDeclarations is { } declared) return DeclarationProjector.ProjectDeclarations(declared);
            // Only modules that own the historical publication format opt in to payload decoding.
            return BridgeFor(registration)?.ActivityType is { } type && Contracts.CompositeStructureCompatibility.ReadsPayloadDeclarations(type)
                ? DeclarationProjector.ProjectDeclarations(source)
                : null;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or NullReferenceException)
        {
            throw NativeMappingRefusedException.Activity(source.ExecutableNodeId,
                "The composite's compiled variable declarations cannot be read. Republish the workflow.");
        }
    }


    internal static IReadOnlyList<string> IterationValues(ExecutableNode source)
    {
        try
        {
            return DeclarationProjector.ProjectIterationValues(source);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw NativeMappingRefusedException.Activity(source.ExecutableNodeId,
                "The composite's published iteration declarations cannot be read. Republish the workflow.");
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

    internal static Contracts.IActivityRegistry? ForCapabilities(IServiceProvider services, KernelHostCapabilities capabilities)
    {
        var registry = services.GetService<Contracts.IActivityRegistry>();
        if (registry is null || Equals(services.GetService<IRuntimeActivityCapabilities>(), capabilities))
            return registry;

        var replacements = services.GetServices<Contracts.IActivitySource>().OfType<LegacyActivitySource>()
            .SelectMany(source => source.Activities().Zip(source.Read(capabilities)))
            .ToDictionary(pair => pair.First, pair => pair.Second);
        return replacements.Count == 0 ? registry : new KernelActivityRegistry(
            registry.All.Select(registration => replacements.GetValueOrDefault(registration, registration)),
            [], services);
    }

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
            ReadBackground(type), new(type.Name, Icon: activity.Icon)
            {
                IsDiscoverable = activity.IsDiscoverable,
                Palette = palette is null ? null : new(palette.ContainerModes ?? [], palette.SlotIds ?? [],
                    palette.AncestorActivityTypes ?? [], palette.ResourceKinds ?? [], palette.Description)
            })
        {
            Result = result is null ? null : ReadResult(result),
            ValueOutcomes = valueOutcomes is null ? null : new(valueOutcomes.InputKey, valueOutcomes.UnmatchedOutcome),
            AccessesWorkflowState = AccessesWorkflowStateAttribute.IsDeclaredBy(type)
        };

        var create = new Lazy<ObjectFactory>(() => ActivatorUtilities.CreateFactory(type, Type.EmptyTypes));
        var registeredCallbacks = typeof(Contracts.IActivityImplementation).IsAssignableFrom(type);
        // The module can extend its pinned runtime registration without changing its legacy authoring descriptor.
        var execution = services.GetKeyedService<Contracts.ActivityRegistrationOptions>(type);
        var registration = new Contracts.ActivityRegistration(descriptor, Activate,
            declaration.Unavailable?.Invoke(services) ?? declaration.Availability?.Invoke(capabilities) ??
            (!registeredCallbacks ? RegisteredLeafInvocation.Refusal(type) : null), declaration.KeyPrefix)
        {
            BeforeExecution = execution?.BeforeExecution,
            UsesInvocationIdentity = execution?.UsesInvocationIdentity == true
        };
        return Register(registration, type, declaration);

        // A module can register an invocation adapter keyed by the declared activity type without changing its catalog.
        // Keyed adapter factories resolve in the module DI scope. Invocation-only state, script and identity services
        // are available through normal activation, whose factory receives the invocation provider.
        Contracts.IActivityImplementation Activate(IServiceProvider scope)
        {
            var keyed = scope as IKeyedServiceProvider;
            if (keyed?.GetKeyedService(typeof(Contracts.IActivity), type) is Contracts.IActivity registered)
                return registered;

            var activity = (IActivity)(keyed?.GetKeyedService(typeof(IActivity), type) ?? create.Value(scope, null));
            return activity as Contracts.IActivityImplementation ?? new LegacyImplementation(activity);
        }
    }

    // Spec 1263: ADR 0101's background trait, which an installed activity declares on its class; null when it does not.
    private static Contracts.BackgroundPlacement? ReadBackground(Type type)
    {
        if (type.GetCustomAttribute<Contracts.BackgroundAttribute>() is { } background)
            return new(TimeoutInputKey(type, background.TimeoutInput), background.DefaultTimeoutMilliseconds, background.TimeoutOutcome);
        if (type.GetCustomAttribute<Kernel.Native.BackgroundAttribute>() is { } native)
            return new(TimeoutInputKey(type, native.TimeoutInput), native.DefaultTimeoutMilliseconds, native.TimeoutOutcome);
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
