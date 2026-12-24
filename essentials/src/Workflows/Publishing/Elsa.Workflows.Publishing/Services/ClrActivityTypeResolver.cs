extern alias ActivityContracts;

using System.Reflection;
using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Primitives.Models;
using Elsa.Primitives.Versioning;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Maps a CLR activity descriptor to the activity's registered CLR type, so publication can read the type's
/// declarations (resume targets, value outcomes, secret binding refusals). Any other consumer, or an alias the
/// registry does not hold, yields <c>null</c>.
/// </summary>
internal static class ClrActivityTypeResolver
{
    internal static Contracts.ActivityRegistration? ResolveRegistration(Contracts.IActivityRegistry? registry, string key, string pin)
        => registry?.All.SingleOrDefault(item => item.Descriptor.Type == key && item.Descriptor.Version == pin) ?? registry?.Find(key, pin);

    internal static string ReadAlias(RuntimeActivityDescriptor descriptor)
    {
        var clrDescriptor = descriptor.Payload.Deserialize<ClrActivityDescriptor>(DescriptorPayloadSerializer.Options);
        if (string.IsNullOrWhiteSpace(clrDescriptor?.TypeAlias))
            throw new JsonException("A CLR activity descriptor requires a non-empty typeAlias member.");
        return clrDescriptor.TypeAlias;
    }

    internal static Type? ResolveRegisteredDeclaration(IWellKnownTypeRegistry wellKnownTypeRegistry, ExecutableNode node,
        Contracts.IActivityRegistry? registry)
    {
        var alias = ReadAlias(node.Descriptor);
        var registration = ResolveRegistration(registry, node.ActivityType, node.ActivityTypeVersion);
        return registration?.ImplementationType is { } implementation &&
            MatchesDeclarationAlias(wellKnownTypeRegistry, node.ActivityType, alias, implementation)
            ? implementation : null;
    }

    // A configured alias may identify the same class. It cannot supply an alternative declaration for a known pin.
    internal static bool MatchesDeclarationAlias(IWellKnownTypeRegistry wellKnownTypeRegistry, string key, string alias, Type declaration) =>
        alias == key || alias == TypeAliasConvention.CanonicalAlias(declaration) ||
        (wellKnownTypeRegistry.TryGetTypeOrDefault(alias, out var aliasedType) && aliasedType == declaration);

    public static Type? Resolve(IWellKnownTypeRegistry wellKnownTypeRegistry, RuntimeActivityDescriptor descriptor,
        string? pinnedVersion = null, IReadOnlyList<RuntimeActivityRegistration>? installed = null,
        Contracts.ActivityRegistration? registration = null, Contracts.IActivityRegistry? installedRegistry = null)
    {
        if (!StringComparer.Ordinal.Equals(descriptor.ConsumerKey, WellKnownRuntimeActivityConsumers.ClrActivity))
            return null;

        var alias = ReadAlias(descriptor);
        if (registration is not null)
            return registration.ImplementationType;
        // A composed activity's declaration owns the version pin. A CLR alias alone has no version.
        if (pinnedVersion is not null && installedRegistry is not null &&
            installedRegistry.All.Any(item => StringComparer.Ordinal.Equals(item.Descriptor.Type, alias)))
            return ResolveRegistration(installedRegistry, alias, pinnedVersion)?.ImplementationType;
        if (installed is { Count: > 0 } && SemVer.TryParse(pinnedVersion, out var pin))
        {
            var declared = installed.Select(item => item.ActivityType)
                .Where(type => type.GetCustomAttribute<ActivityAttribute>(inherit: false)?.Type == alias).ToArray();
            if (declared.Length > 0)
            {
                // Prefer the class that authored the persisted contract. Only fall forward within its major.
                var compatible = declared.Select(type => (Type: type, Version: ActivityTypeMetadata.GetRegisteredVersion(type)))
                    .Select(item => (item.Type, Pin: SemVer.TryParse(item.Version, out var version) ? (SemVer?)version : null))
                    .Where(item => item.Pin is { } version && version.Major == pin.Major && version >= pin)
                    .OrderBy(item => item.Pin == pin ? 0 : 1).ThenByDescending(item => item.Pin)
                    .FirstOrDefault();
                return compatible.Type;
            }
        }

        return wellKnownTypeRegistry.TryGetTypeOrDefault(alias, out var activityType) &&
               activityType != typeof(object)
            ? activityType
            : null;
    }
}
