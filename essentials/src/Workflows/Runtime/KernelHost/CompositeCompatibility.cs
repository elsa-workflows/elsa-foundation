using System.Runtime.CompilerServices;
using Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost;

// Keep the module's declarations about older compiled material with the installed registration.
internal sealed class CompositeCompatibility(Type activityType)
{
    private static readonly ConditionalWeakTable<ActivityRegistration, CompositeCompatibility> Compatibility = new();

    internal static CompositeCompatibility? ForRegistration(ActivityRegistration registration) =>
        Compatibility.TryGetValue(registration, out var compatibility) ? compatibility : ForExactRegistration(registration);

    internal static void RecordLegacyDeclaration(ActivityRegistration registration, Type activityType)
    {
        if (typeof(CompositeActivity).IsAssignableFrom(activityType) && ForExactRegistration(registration) is null)
            Compatibility.Add(registration, new CompositeCompatibility(activityType));
    }

    internal static CompositeCompatibility? ForExactRegistration(ActivityRegistration registration)
    {
        if (registration is not
            {
                FactoryBindsDeclaredImplementation: true,
                ImplementationType: { } implementation,
                Descriptor.Kind: ActivityKind.Composite
            } ||
            registration.BindingImplementationType != implementation || !typeof(CompositeActivity).IsAssignableFrom(implementation))
            return null;

        return Compatibility.GetValue(registration, static entry => new CompositeCompatibility(entry.ImplementationType!));
    }

    public string? PersistedFrameType { get; } = CompositeStructureCompatibility.LegacyFrameType(activityType);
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
