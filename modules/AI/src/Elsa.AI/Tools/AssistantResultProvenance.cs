using Elsa.AI.Core.Tools;

namespace Elsa.AI.Tools;

/// <summary>Freezes the engine's preparation identity without altering a module's observed outcome.</summary>
internal static class AssistantResultProvenance
{
    public static AssistantToolResult Stamp(AssistantToolResult result, AssistantPreparedToolInvocation preparation)
    {
        var access = new AssistantToolResultAccess(preparation.ModuleId, preparation.ToolContractVersion, preparation.Target)
        { DisclosureSourceId = preparation.DisclosureSourceId, InvocationId = preparation.InvocationId };
        return result.Access == access ? result : result with { Access = access };
    }
}
