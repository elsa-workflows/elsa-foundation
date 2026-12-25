using Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost;

// Keep the module's declarations about older compiled material with the installed registration.
internal sealed class CompositeCompatibility(Type activityType)
{
    internal static CompositeCompatibility? ForRegistration(ActivityRegistration registration) =>
        registration.ImplementationType is { } implementation && typeof(CompositeActivity).IsAssignableFrom(implementation)
            ? new CompositeCompatibility(implementation)
            : null;

    public bool ReadsPayloadDeclarations { get; } = CompositeStructureCompatibility.ReadsPayloadDeclarations(activityType);

    public bool ReadsVersion(string version) => CompositeStructureCompatibility.ReadsVersion(activityType, version);

    // Older artifacts can list an iteration value whose module disabled it in the compiled input.
    public IEnumerable<(string Name, string Input)> IterationVisibilityRules(IReadOnlyList<string> names)
    {
        foreach (var name in names)
            if (CompositeStructureCompatibility.HiddenIterationInput(activityType, name) is { } input)
                yield return (name, input);
    }
}
