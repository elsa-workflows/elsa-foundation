using System.Reflection;

namespace Elsa.Activities;

/// <summary>Reports the legacy publication representations recognized by a composite implementation.</summary>
public static class CompositeStructureCompatibility
{
    /// <summary>The committed frame discriminator retained by a composite port.</summary>
    public static string? LegacyFrameType(Type activity) =>
        activity.GetCustomAttribute<LegacyCompositeCheckpointAttribute>()?.FrameType;

    /// <summary>Whether the implementation reads scope declarations from its historical structure payload.</summary>
    public static bool ReadsPayloadDeclarations(Type activity) =>
        activity.IsDefined(typeof(ReadsPublishedScopeDeclarationsAttribute), inherit: false);

    /// <summary>Whether the implementation reads the given older structure version.</summary>
    public static bool ReadsVersion(Type activity, string version) =>
        activity.GetCustomAttributes<ReadsCompositeStructureVersionAttribute>().Any(reader => reader.Version == version);

    /// <summary>The legacy Boolean input that hides the specified iteration value, if one was published.</summary>
    public static string? HiddenIterationInput(Type activity, string name) =>
        activity.GetCustomAttributes<LegacyIterationVisibilityAttribute>().FirstOrDefault(value => value.Name == name)?.HideWhenFalse;
}

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class LegacyCompositeCheckpointAttribute(string frameType) : Attribute
{
    public string FrameType { get; } = frameType;
}

internal interface IFlowchartMutation
{
    int GraphFlaws { get; }
    bool TurnLocalJoinOrdinal { get; }
}
