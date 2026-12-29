namespace Elsa.Activities.Design.Tests;

/// <summary>The registry of a host that has the given activities installed. Also compiled into the workflow design tests.</summary>
internal static class InstalledActivities
{
    public static IActivityRegistry Registry(params (string Type, string Version)[] activities) =>
        new ActivityRegistry(activities.Select(activity => Registration(activity.Type, activity.Version)));

    public static ActivityRegistration Registration(string type, string version, bool discoverable = true) =>
        new(new ActivityDescriptor(type, version, ActivityKind.Leaf, [], [], ["Done"], [], null, false, SideEffectProfile.ReplaySafe, false, false, null,
            new ActivityPresentation(type) { IsDiscoverable = discoverable }), (_, _) => throw new NotSupportedException());
}
