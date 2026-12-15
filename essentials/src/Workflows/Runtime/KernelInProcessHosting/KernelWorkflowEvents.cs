using System.Text.Json;
using Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>Delivers module event keys inside the tenant selected by the shell.</summary>
internal sealed class KernelWorkflowEvents(KernelShellRuntime runtime, Contract.BoundScope tenant, ActivityKeyRegistry keys)
    : IWorkflowEvents
{
    public async ValueTask PublishAsync(string key, JsonElement? payload, PublishOptions options, CancellationToken cancellationToken = default)
    {
        RequireRegistered(key);
        ArgumentNullException.ThrowIfNull(options);
        var ingress = await runtime.IngressAsync(cancellationToken);
        var admission = await ingress.SendAsync(tenant, new Contract.Target.Event(key), options.EventId, Contract.Kinds.Event,
            payload?.GetRawText(), new(KeepFor: options.KeepFor), cancellationToken);
        if (admission.Outcome == Contract.AdmissionOutcome.Refused)
            throw new InvalidOperationException($"The runtime refused the event publication ({admission.Reason}).");
    }

    public async ValueTask<EventReply> RequestAsync(string key, JsonElement? payload, RequestOptions options,
        CancellationToken cancellationToken = default)
    {
        RequireRegistered(key);
        ArgumentNullException.ThrowIfNull(options);
        if (options.ServedStart is not null) return new(EventReplyStatus.Refused);

        var ingress = await runtime.IngressAsync(cancellationToken);
        var reply = await ingress.RequestAsync(tenant, new Contract.Target.Event(key) { SingleWait = true }, options.EventId,
            Contract.Kinds.Event, payload?.GetRawText(), null,
            new(null, options.Deadline.ToUnixTimeMilliseconds(), options.ReplyBeforeCommit), cancellationToken);
        var runId = reply.Actor?.Id;
        if (reply.RefusalReason is { } refusal)
            return new(EventReplyStatus.Refused, RunId: runId, Refusal: refusal switch
            {
                Contract.RefusalReason.RateLimited => EventRefusal.RateLimited,
                Contract.RefusalReason.NodeBusy => EventRefusal.Busy,
                Contract.RefusalReason.InboxFull => EventRefusal.InboxFull,
                _ => null
            }, RetryAfter: reply.RetryAfter);
        if (reply.Error is { } error)
            return new(error switch
            {
                "no waiter" => EventReplyStatus.NoReceiver,
                "timeout" => EventReplyStatus.TimedOut,
                "lost" => EventReplyStatus.HostLost,
                _ => EventReplyStatus.Refused
            }, RunId: runId);

        var status = reply.Status switch
        {
            Contract.ActorStatus.Finished => EventRunStatus.Finished,
            Contract.ActorStatus.Faulted => EventRunStatus.Faulted,
            Contract.ActorStatus.Cancelled => EventRunStatus.Cancelled,
            _ => (EventRunStatus?)null
        };
        return reply.Channel is not null
            ? new(EventReplyStatus.Replied, JsonSerializer.SerializeToElement(reply.Item), runId)
            : new(EventReplyStatus.Ended, RunId: runId, RunStatus: status);
    }

    private void RequireRegistered(string key)
    {
        if (keys.Find(key) is null)
            throw new ArgumentException("The event key must use a registered namespace and fit within 1,024 UTF-8 bytes.", nameof(key));
    }
}
