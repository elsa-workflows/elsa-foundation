using Elsa.Workflows.Runtime.Core.Models;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

public static partial class NativeExecutableMapper
{
    private sealed partial class Mapping
    {
        private IReadOnlySet<string> MapStandaloneComposite(ExecutableNode source, Native.Node node, Children children, Scope scope)
        {
            if (Native.PrototypeCompositeShape.Definition(node.Type) is not { } prototype) return NoConsumedInputs;
            var context = new StandaloneDefinition(this, source, node, children, scope);
            prototype.Map(context);
            return context.ConsumedInputs;
        }
    }

    // The registry-free caller retains access to the standalone Native model. Its shape rules are supplied by that
    // model's own activities. A registered composite instead supplies the shape and executes through the module contract.
    private sealed class StandaloneDefinition(Mapping mapping, ExecutableNode source, Native.Node node, Children children, Scope scope)
        : Native.PrototypeCompositeDefinition
    {
        internal HashSet<string> ConsumedInputs { get; } = new(StringComparer.Ordinal);
        internal override Native.Node Node => node;
        internal override string? StructureVersion => source.Structure?.SchemaVersion;
        internal override T ReadStructure<T>(string label, string kind, string version) => Mapping.Read<T>(source, label, kind, version);
        internal override IReadOnlyList<string> Children(string slot) => children.InSlot(slot).ToArray();

        internal override void Place(string child, string? slot = null, bool iterationScope = false)
        {
            var childScope = iterationScope ? scope.InLoop(node.Id, node.Type) : scope;
            var mapped = mapping.MapNode(children.Take(child), childScope);
            node.Children.Add(slot is null ? mapped : Mapping.Slotted(mapped, slot));
        }

        internal override bool TryReadInput(string key, out Native.Binding? binding)
        {
            binding = null;
            if (!source.InputBindings.TryGetValue(key, out var input)) return false;
            binding = mapping.MapBinding(input, node.Id, key, scope);
            ConsumedInputs.Add(key);
            return true;
        }

        internal override Exception Refuse(string reason, string? refusedNode = null) =>
            NativeMappingRefusedException.Activity(refusedNode ?? node.Id, reason);
    }
}
