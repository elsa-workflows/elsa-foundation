using System.Security.Cryptography;
using System.Text;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Serving;

internal static class EngineScheduleClaim
{
    internal static WorkflowTriggerBinding Create(WorkflowExecutableIdentity identity, string activationId,
        string slotId, NativeSchedule schedule, DateTimeOffset createdAt) =>
        EnginePublicationClaim.Create(identity, activationId, slotId, schedule.Node, RuntimeScheduleOccurrence.ReservationType, Key(schedule),
            new Dictionary<string, string>
            {
                [RuntimeScheduleControl.ScheduleKeyMetadata] = schedule.Key,
                [RuntimeScheduleControl.ScheduleStimulusMetadata] = Stimulus(schedule)
            }, createdAt);

    internal static bool Matches(WorkflowTriggerBinding binding, EngineServedSlot slot, NativeSchedule schedule) =>
        binding.IsActive && binding.ActivationId == slot.ActivationId && binding.SlotId == slot.SlotId &&
        binding.ArtifactId == slot.Workflow.Id && binding.DefinitionId == slot.DefinitionId &&
        binding.ExecutableNodeId == schedule.Node && binding.StimulusType == RuntimeScheduleOccurrence.ReservationType &&
        binding.StimulusHash == Key(schedule);

    internal static string Stimulus(NativeSchedule schedule)
    {
        var value = schedule.Kind == NativeSchedule.Cron
            ? string.Join(' ', schedule.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            : schedule.Value.Trim();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(schedule.Kind + "\n" + value)));
    }

    private static string Key(NativeSchedule schedule) => RuntimeScheduleOccurrence.ReservationKey(schedule.Key);
}
