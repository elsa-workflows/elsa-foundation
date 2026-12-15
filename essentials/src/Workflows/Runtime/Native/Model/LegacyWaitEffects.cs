namespace Kernel.Native;

internal sealed partial class Burst
{
    // HTTP and User Tasks are still on their existing transports until their own ADR 0101 slices.
    // The prototype Event messages remain readable by the legacy test/model adapter.
    private void RegisterLegacyTrigger(Frame frame, string id, Trigger trigger)
    {
        switch (trigger)
        {
            case UserTaskWaitTrigger task:
                RegisterUserTask(frame, id, task.Request);
                break;
            case EventTrigger e:
            {
                // A correlated wait also hears an uncorrelated publish, on the name's own key (spec 1259).
                var correlationKey = e.CorrelationId is { } correlation ? EventCorrelation.Key(e.Name, correlation) : null;
                _s.Waits[id] = new WaitEntry(frame.Id, "event", EventCorrelation.Key(e.Name)) { CorrelationKey = correlationKey, Expires = e.ExpiresAt };
                turn.Subscribe(EventCorrelation.Key(e.Name), id);
                if (correlationKey is not null) turn.Subscribe(correlationKey, id);
                break;
            }
            case HttpTrigger h:
                // A path resolved from a route template keeps its values' case; any other path is a literal route's.
                var key = h.Resolved ? HttpRoutes.ResolvedKey(h.Method, h.Path) : HttpRoutes.Key(h.Method, h.Path);
                if (options.StampPreparedHttpWaits && h.CanonicalTemplate is { } template)
                    id += HttpRoutes.PreparedWaitSuffix(template);
                _s.Waits[id] = new WaitEntry(frame.Id, "event", key);
                turn.Subscribe(key, id);
                break;
            default:
                throw new InvalidOperationException($"Unsupported wait trigger '{trigger.GetType().Name}'.");
        }
    }

    private void ApplyLegacyEffect(Frame frame, Effect effect)
    {
        switch (effect)
        {
            case PublishEffect { Local: true } p:
                // Only this instance hears it, after this turn commits (spec 1259): no kernel publish, so no start.
                turn.SendToSelf(NativeKinds.LocalEvent, new LocalEventPublished(p.Event, p.CorrelationId, p.Payload));
                break;
            case PublishEffect p:
                // A correlated publish reaches only the waits that hold its correlation id; Event starts listen on the
                // name's own key, so it starts no run on this host (spec 1259 FR-004).
                turn.Publish(p.CorrelationId is { } correlation ? EventCorrelation.Key(p.Event, correlation) : EventCorrelation.Key(p.Event),
                    p.Payload?.ToJsonString(), options.EventWindow);
                break;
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
