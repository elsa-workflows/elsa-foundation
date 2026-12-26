using Elsa.Activities;
using Elsa.Serialization.Core;

namespace Elsa.Workflows.Engine.Serving;

/// <summary>A request start's exact served slot generation. An unrelated slot cannot invalidate this binding.</summary>
internal static class ServedRequestStart
{
    internal static string Token(EngineServedSlot slot, string node, TriggerStart start) =>
        JsonHashInput.Hash(
            new { slot.SlotId, slot.DefinitionId, slot.Revision, slot.ActivationId, Workflow = slot.Workflow.Id,
                slot.Workflow.ExecutableSelection, Node = node, start.Key });
}
