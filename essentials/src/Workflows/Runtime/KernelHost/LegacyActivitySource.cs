using System.Reflection;
using System.Text.Json;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Primitives.Versioning;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Contracts = Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Projects declarations from modules whose callbacks are still executed by the transitional runtime.</summary>
internal sealed class LegacyActivitySource : Contracts.IActivitySource
{
    private readonly Lazy<Contracts.ActivityRegistration[]> _registrations;

    public LegacyActivitySource(IEnumerable<RuntimeActivityRegistration> declarations, IServiceProvider services)
    {
        var registeredTypes = declarations.ToArray();
        _registrations = new(() => registeredTypes.Select(declaration => Registration(declaration, services)).ToArray());
    }

    public IEnumerable<Contracts.ActivityRegistration> Activities() => _registrations.Value;

    private static Contracts.ActivityRegistration Registration(RuntimeActivityRegistration declaration, IServiceProvider services)
    {
        var type = declaration.ActivityType;
        var key = ActivityTypeMetadata.GetDeclaredActivityType(type) ??
            throw new InvalidOperationException($"Activity class '{type.FullName}' must declare an activity key.");
        var version = VersionOf(type);
        var result = ActivityTypeMetadata.GetAtomicResultType(type);
        var activity = type.GetCustomAttribute<ActivityAttribute>(inherit: false);
        var structure = type.GetCustomAttribute<ActivityStructureAttribute>();
        var slots = type.GetCustomAttributes<ActivityChildSlotAttribute>().Select(slot =>
            new Contracts.ActivitySlotDescriptor(slot.Name, slot.Cardinality, slot.Property, slot.DisplayName)
            {
                CollectionProperty = slot.CollectionProperty, ChildProperty = slot.ChildProperty, LabelProperty = slot.LabelProperty,
                SlotNameTemplate = slot.SlotNameTemplate, ItemIdProperty = slot.ItemIdProperty, ConditionProperty = slot.ConditionProperty
            }).ToArray();
        var trigger = ActivityTypeMetadata.IsTrigger(type);
        var kind = structure is not null || typeof(IRuntimeStructuralActivity).IsAssignableFrom(type) ? Contracts.ActivityKind.Composite :
            trigger || typeof(IStatefulActivity).IsAssignableFrom(type) ? Contracts.ActivityKind.Waiting : Contracts.ActivityKind.Leaf;
        var outcomes = type.GetCustomAttributes<ActivityOutcomeAttribute>().Select(outcome => outcome.Key).ToArray();
        var descriptor = new Contracts.ActivityDescriptor(key, version, kind,
            type.GetProperties(BindingFlags.Instance | BindingFlags.Public).Select(ReadInput).OfType<Contracts.ActivityInputDescriptor>().ToArray(),
            result?.GetProperties(BindingFlags.Instance | BindingFlags.Public).Select(ReadOutput).OfType<Contracts.ActivityOutputDescriptor>().ToArray() ?? [],
            outcomes.Length == 0 ? ["Done"] : outcomes, slots,
            structure is null ? null : new(structure.Kind, structure.SchemaVersion, structure.Mode, structure.SupportsScopedVariables),
            trigger, type.GetCustomAttribute<ActivitySideEffectProfileAttribute>()?.Profile == SideEffectProfile.ReplaySafe
                ? Contracts.SideEffectProfile.ReplaySafe
                : Contracts.SideEffectProfile.External,
            false, false, null, new(type.Name, Icon: activity?.Icon) { IsDiscoverable = activity?.IsDiscoverable ?? true })
        {
            Result = result is null ? null : new(TypeAliasConvention.CanonicalAlias(result))
        };

        var create = new Lazy<ObjectFactory>(() => ActivatorUtilities.CreateFactory(type, Type.EmptyTypes));
        return new(descriptor, scope => new LegacyImplementation((IActivity)create.Value(scope, null)),
            declaration.Unavailable?.Invoke(services));
    }

    private static string VersionOf(Type type)
    {
        if (type.GetCustomAttribute<VersionAttribute>() is { } declared)
            return declared.Version;
        var informational = type.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (informational is not null && SemVer.TryParse(informational, out _))
            return informational;
        var version = type.Assembly.GetName().Version!;
        return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }

    private static Contracts.ActivityInputDescriptor? ReadInput(PropertyInfo property)
    {
        if (property.GetCustomAttribute<ActivityInputAttribute>() is not { } input)
            return null;

        return new(input.Key ?? property.Name, TypeAliasConvention.CanonicalAlias(property.PropertyType),
            property.IsDefined(typeof(RequiredAttribute)), input.IsSensitive || input.IsCredential, input.IsCredential,
            ConnectionType: property.GetCustomAttribute<ActivityConnectionAttribute>()?.ConnectionType)
        {
            DisplayName = input.DisplayName ?? property.Name, Description = input.Description, Category = input.Category, Order = input.Order,
            IsNullable = new NullabilityInfoContext().Create(property).WriteState == NullabilityState.Nullable,
            DefaultSyntax = input.DefaultSyntax, UIHint = input.UIHint,
            Options = (input.Options ?? []).Select(option => new Contracts.ActivityInputOptionDescriptor(option,
                JsonSerializer.SerializeToElement(option))).ToArray(),
            OptionsProvider = input.OptionsProvider, OptionsProviderDependencies = input.OptionsProviderDependencies ?? []
        };
    }

    private static Contracts.ActivityOutputDescriptor? ReadOutput(PropertyInfo property)
    {
        if (property.GetCustomAttribute<OutputAttribute>() is not { } output)
            return null;

        return new(output.Key ?? property.Name, TypeAliasConvention.CanonicalAlias(property.PropertyType), output.Path,
            output.IsRequired, output.HasSourceRepresentation ? output.SourceRepresentation : null)
        {
            DisplayName = output.DisplayName ?? property.Name, Description = output.Description,
            IsNullable = new NullabilityInfoContext().Create(property).ReadState == NullabilityState.Nullable
        };
    }

    private sealed record LegacyImplementation(IActivity Activity) : Contracts.IActivityImplementation;
}
