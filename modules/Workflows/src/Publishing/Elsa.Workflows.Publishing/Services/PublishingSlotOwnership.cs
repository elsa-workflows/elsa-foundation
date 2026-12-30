using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Publishing.Services;

internal static class PublishingSlotOwnership
{
    /// <summary>Whether Publishing put this slot in service. Only the source that did can withdraw it.</summary>
    public static bool IsOwnedByPublishing(this WorkflowActivationSlot slot) =>
        slot.Source?.IsSameOwnerAs(PublicationActivator.Source) == true;
}
