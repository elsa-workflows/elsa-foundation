using System.Security.Cryptography;
using System.Text.Json;
using Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>A request start's exact served slot generation. An unrelated slot cannot invalidate this binding.</summary>
internal static class ServedRequestStart
{
    internal static string Token(KernelServedSlot slot, string node, TriggerStart start) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { slot.SlotId, slot.DefinitionId, slot.Revision, slot.ActivationId, Workflow = slot.Workflow.Id,
                slot.Workflow.ExecutableSelection, Node = node, start.Key })));
}
