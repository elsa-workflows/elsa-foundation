using System.Reflection;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Primitives.Versioning;

namespace Elsa.Activities.Runtime.Core.Attributes;

/// <summary>
/// Reads the CLR authoring metadata shared by design-time reconciliation and publish-time compilation.
/// </summary>
public static class ActivityTypeMetadata
{
    private static readonly string TriggerAttributeName = typeof(TriggerActivityAttribute).FullName!;

    public static string? GetDeclaredActivityType(Type type)
    {
        var declaration = type.GetCustomAttributesData().FirstOrDefault(attribute => attribute.AttributeType.FullName == typeof(ActivityAttribute).FullName);
        if (declaration?.ConstructorArguments.FirstOrDefault().Value is string declaredKey)
            return declaredKey;

        var field = type.GetField("ActivityType", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        return field is { IsLiteral: true, IsInitOnly: false } &&
               field.GetRawConstantValue() is string activityType &&
               !string.IsNullOrWhiteSpace(activityType)
            ? activityType
            : null;
    }

    /// <summary>The registered class's authored version, or the semantic version of its installed assembly.</summary>
    public static string GetRegisteredVersion(Type type)
    {
        if (type.GetCustomAttribute<VersionAttribute>() is { } declared)
            return declared.Version;
        var informational = type.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (informational is not null && SemVer.TryParse(informational, out _))
            return informational;
        var version = type.Assembly.GetName().Version!;
        return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }

    /// <summary>
    /// The atomic result type an activity declares through <c>IActivityResult&lt;TResult&gt;</c>, the same rule publish-time
    /// compilation applies to an activity's <c>$result</c>; null when it declares none or more than one.
    /// </summary>
    public static Type? GetAtomicResultType(Type type)
    {
        var results = type.GetInterfaces()
            .Where(candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IActivityResult<>))
            .Select(candidate => candidate.GetGenericArguments()[0])
            .Distinct()
            .ToArray();
        return results.Length == 1 ? results[0] : null;
    }

    public static bool IsTrigger(Type type) =>
        type.GetCustomAttributesData().Any(attribute => attribute.AttributeType.FullName == TriggerAttributeName);
}
