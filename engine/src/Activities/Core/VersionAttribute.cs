using System.Reflection;
using Elsa.Primitives.Versioning;

namespace Elsa.Activities;

/// <summary>Gives an activity class a SemVer 2.0.0 version of its own. Without it the class has the version of its assembly.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class VersionAttribute(string version) : Attribute
{
    /// <summary>The author-declared SemVer 2.0.0 version string.</summary>
    public string Version { get; } = version;

    /// <summary>The version an activity class is registered with: the one it declares, else the version of its assembly.</summary>
    /// <exception cref="InvalidOperationException">The declared version is not SemVer 2.0.0, or the class has none.</exception>
    public static string Of(Type activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (activity.GetCustomAttribute<VersionAttribute>() is { } declared)
        {
            if (SemVer.TryParse(declared.Version, out _))
                return declared.Version;
            throw new InvalidOperationException($"Activity class '{activity.FullName}' declares invalid version '{declared.Version}'.");
        }

        return Of(activity.Assembly) ?? throw new InvalidOperationException($"Activity class '{activity.FullName}' has no semantic version.");
    }

    /// <summary>The version of the package that <paramref name="assembly"/> comes from.</summary>
    internal static string? Of(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (informational is not null && SemVer.TryParse(informational, out _))
            return informational;
        return assembly.GetName().Version is { } version ? $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}" : null;
    }
}
