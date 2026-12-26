using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.SampleActors;

// The historical experiment harnesses invoke these methods by reflection.
internal static class ChildRegistry
{
    internal static List<CreationAddress> Read(string? json) => Elsa.Workflows.Engine.Durable.ChildRegistry.Read(json);
    internal static string? Write(List<CreationAddress> children) => Elsa.Workflows.Engine.Durable.ChildRegistry.Write(children);
}
