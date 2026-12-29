using Elsa.Actors.Addressing;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;

namespace Elsa.Workflows.Engine.Commit;

/// <summary>
/// Sends live output to the callers that wait for it, such as an HTTP request that waits for its workflow's response.
/// The rule: a caller hears what a turn produced after the turn's commit has landed. A caller whose route opted out
/// hears it when the turn ends, and a turn that writes nothing has no commit to wait for. A caller's wait ends with the
/// workflow, or at the caller's own deadline, after which it is sent nothing.
/// So the Worker releases a turn's output in two passes: the early pass when the turn has ended, for the callers that
/// opted out of waiting for the commit, and the late pass once the commit has landed, for all others.
/// It keeps no state: the callers of a workflow are <see cref="Slot.Replies"/>. This class adds a caller there and
/// removes it; the Worker only moves the list when two names turn out to be one workflow. A reply is not durable: a
/// failed send is dropped.
/// <see cref="Release"/>, <see cref="ReleaseExplicit"/> and <see cref="Unpin"/> change a workflow's callers. The Worker
/// calls them when a turn ends and where it applies a commit: in its pass, or in a drain (of a stand-down or of a host
/// that stops), which runs only when no commit is in flight. <see cref="End"/> changes nothing; it is also reached
/// from the Worker's reset, which a stand-down runs on another thread under the Worker's turn lock.
/// </summary>
internal sealed class ReplySender(WorkerOptions options, Func<long> now)
{
    /// <summary>
    /// Releases what a turn emitted, on one of the two passes. A consumed message that carried a reply address joins the
    /// workflow's callers. On the early pass (<paramref name="early"/>) the callers that opted out of waiting for the
    /// commit get the output. On the late pass, when the commit has landed or the turn had nothing to write, the other
    /// callers get it, and every caller is told the end when the workflow ends.
    /// </summary>
    public void Release(TurnOutcome unit, ReplyRelease release, bool early = false)
    {
        if (unit.Slot is not { } slot) return;
        // An explicit winner also supersedes a route attached by an earlier turn of this actor.
        foreach (var reply in unit.Replied)
            if (reply.FromFoundation) slot.Replies.Remove(reply.Route);
        foreach (var item in unit.Consumed)
        {
            // Opening a generated root's Park returns its held control to the durable inbox. Its
            // caller belongs to the later command settlement, while a kept fault input answers here.
            if (unit.OpensPark && unit.Row?.FoundationDispatchHeader is not null &&
                item.Message is { InboxScope: InboxKey.FoundationOccurrenceScope, Operator.RootHeldReply: true }) continue;
            if (item.ReplyRoute is not { } route || Expired(route.Address) || unit.Replied.Any(r => r.Message == item.Message.InboxKey))
                continue;
            // An opted-out bound caller already reached its first authored output on the early pass.
            if (!early && !Has(Flaw.EmitBeforeCommit) && route.Tenant is not null && unit.Emitted.Count != 0 &&
                ReplyTo.Parse(route.Address).BeforeCommit)
                continue;
            slot.Replies.Add(route);
        }
        var callers = slot.Replies.Where(route => Has(Flaw.EmitBeforeCommit) || ReplyTo.Parse(route.Address).BeforeCommit == early).ToList();
        for (var i = 0; i < unit.Emitted.Count; i++)
            foreach (var to in callers)
            {
                // A bound request takes any authored output. Its end is an answer only if no output was released.
                if (to.Tenant is not null)
                {
                    if (i != 0) continue;
                    slot.Replies.Remove(to);
                }
                Send(to, $"{Origin(unit)}#{unit.Revision}.{i}", unit.Emitted[i].Channel, unit.Emitted[i].Item, revision: unit.Revision, release: release);
            }
        if (early || unit.Status == InstanceStatus.Running) return;
        foreach (var to in slot.Replies) Send(to, Origin(unit) + "#end", null, null, unit.Status, unit.Status is null ? "missing" : null);
        slot.Replies.Clear();
    }

    /// <summary>
    /// The replies a turn addressed to the caller of one of its inputs. A reply of an actor's turn to a caller that
    /// opted out of waiting for the commit goes on the early pass; every other reply goes once the commit has landed.
    /// </summary>
    public void ReleaseExplicit(TurnOutcome unit, bool early)
    {
        for (var i = 0; i < unit.Replied.Count; i++)
        {
            var reply = unit.Replied[i];
            if ((reply.FromFoundation && ReplyTo.Parse(reply.To).BeforeCommit) != early) continue;
            Send(reply.Route, $"{Origin(unit)}#{unit.Revision}.reply:{i}", reply.Channel, reply.Item, refusedInput: reply.RefusedInput);
        }
    }

    /// <summary>Tells a caller that its wait is over without a result: its work was lost with the ownership, or its workflow is gone.</summary>
    public void End(LiveReplyRoute route, string key, string error) => Send(route, key, null, null, error: error);

    /// <summary>
    /// A caller's reply address expires at its deadline (the route's timeout). The owner then forgets it, so
    /// it no longer keeps the instance in memory, and sends it nothing more; the caller has had its timeout.
    /// </summary>
    private bool Expired(string to) => !Has(Flaw.KeepExpiredCallers) && ReplyTo.Parse(to).Deadline <= now();

    /// <summary>Forgets the callers whose deadline has passed, so that they no longer keep their workflow in memory.</summary>
    public void Unpin(IEnumerable<Slot> slots)
    {
        foreach (var slot in slots) slot.Replies.RemoveWhere(route => Expired(route.Address));
    }

    private static string Origin(TurnOutcome unit) => CreationAddress.Origin(unit.Instance, (unit.Row ?? unit.Slot?.Row)?.Creation ?? 0);

    private void Send(LiveReplyRoute route, string key, string? channel, object? item, InstanceStatus? status = null, string? error = null, long revision = 0, ReplyRelease? release = null, Message? refusedInput = null)
    {
        if (Expired(route.Address)) return;        // past its deadline the reply is dropped
        var (node, request, _, _) = ReplyTo.Parse(route.Address);
        if (options.Transport is not { } transport) return;
        var reply = new Reply(request, key, channel, item, status, error) { Tenant = route.Tenant };
        try { transport.Send(node, reply); }
        catch (Exception) { return; } // Losing live output cannot abandon a prepared or landed commit.
        if (release is { } phase) options.OnEmittedReply?.Invoke(node, reply, revision, phase);
        if (refusedInput is not null) options.OnCreationRefused?.Invoke(node, reply, refusedInput);
    }

    private bool Has(Flaw flaw) => (options.Flaws & flaw) != 0;
}
