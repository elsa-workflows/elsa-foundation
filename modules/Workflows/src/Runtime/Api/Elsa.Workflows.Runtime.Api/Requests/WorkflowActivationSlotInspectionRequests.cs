namespace Elsa.Workflows.Runtime.Api.Requests;

internal sealed record ListWorkflowActivationSlots(string DefinitionId);

internal sealed record GetWorkflowActivationSlot(string DefinitionId, string SlotName);
