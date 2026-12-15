namespace Kernel.Native;

internal sealed partial class Burst
{
    // User Tasks remain on their existing transport until their own ADR 0101 slice.
    private void RegisterLegacyTrigger(Frame frame, string id, Trigger trigger)
    {
        switch (trigger)
        {
            case UserTaskWaitTrigger task:
                RegisterUserTask(frame, id, task.Request);
                break;
            default:
                throw new InvalidOperationException($"Unsupported wait trigger '{trigger.GetType().Name}'.");
        }
    }

    private void ApplyLegacyEffect(Frame frame, Effect effect)
    {
        switch (effect)
        {
            case EmitEffect e:
                // The kernel's live output: it knows who waits (the reply addresses of the messages this instance
                // consumed), releases it after this turn's commit, and a request takes only its first response.
                turn.Emit(e.Channel, e.Item);
                break;
            case OutboundEffect o:
                // Round 5 C: the host sends it now, with the key the activity put in it. Nothing is recorded for it: the
                // key is derived from the node, iteration path and attempt the commit already carries, so a replay re-derives it.
                var path = IterationPath(frame);
                turn.SendOutbound(frame.Id, frame.Node, path, frame.Attempt, EffectKeyOf(frame, path), o);
                break;
            default:
                throw new InvalidOperationException($"Unsupported activity effect '{effect.GetType().Name}'.");
        }
    }
}
