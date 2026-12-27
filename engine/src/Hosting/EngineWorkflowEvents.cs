using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Engine.Serving.ActivationStrategies;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Elsa.Activities;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>Delivers module event keys inside the tenant selected by the shell.</summary>
internal sealed class EngineWorkflowEvents(EngineShellRuntime runtime, Contract.BoundScope tenant, ActivityKeyRegistry keys, EngineServing serving,
    WorkflowActivationStrategies strategies) : IWorkflowEvents
{
    public async ValueTask PublishAsync(string key, JsonElement? payload, PublishOptions options, CancellationToken cancellationToken = default)
    {
        RequireRegistered(key);
        ArgumentNullException.ThrowIfNull(options);
        var ingress = await runtime.IngressAsync(cancellationToken);
        var admission = await ingress.SendAsync(tenant, new Contract.Target.Event(key), options.EventId, ActorCore.Kinds.Event,
            payload?.GetRawText(), new(KeepFor: options.KeepFor), cancellationToken);
        if (admission.Outcome == Contract.AdmissionOutcome.Refused)
            throw new InvalidOperationException($"The runtime refused the event publication ({admission.Reason}).");
    }

    public async ValueTask<EventReply> RequestAsync(string key, JsonElement? payload, RequestOptions options,
        CancellationToken cancellationToken = default)
    {
        RequireRegistered(key);
        ArgumentNullException.ThrowIfNull(options);
        if (options.AllowMultipleWaiters && (options.ServedStart is not null || options.StartWithoutReply))
            return new(EventReplyStatus.Refused);
        var target = (Contract.Target)new Contract.Target.Event(key) { SingleWait = !options.AllowMultipleWaiters };
        var kind = ActorCore.Kinds.Event;
        var input = payload?.GetRawText();

        if (options.ServedStart is { } served)
        {
            if (serving.ResolveRequestStart(served, key) is not { } exact)
                return new(EventReplyStatus.NoReceiver);
            var (slot, node) = exact;
            if (serving.ProtectsRequestStarts && slot.RequestPublication is null)
                return new(EventReplyStatus.NoReceiver);
            var start = NativeExecutionModel.Start(slot.Workflow.Id, slot.RequestStartMode, null, node,
                input is null ? null : JsonNode.Parse(input), slot.DefinitionId)
                with { ExecutableSelection = slot.Workflow.ExecutableSelection };
            var spec = slot.RequestPublication is { } publication ? WorkflowActor.StartPublished(start, publication) : WorkflowActor.Start(start);
            spec = spec with { ExclusiveKey = strategies.GetExclusiveKey(slot.Workflow, correlationId: null) };
            if (spec.Ephemeral) return await RequestInMemoryAsync(slot, spec, options, cancellationToken);
            target = new Contract.Target.Start(spec);
            kind = ActorCore.Kinds.Start;
            input = null;
        }
        else if (options.StartWithoutReply)
            return new(EventReplyStatus.Refused);

        var ingress = await runtime.IngressAsync(cancellationToken);
        if (options.ServedStart is { } selected && serving.ResolveRequestStart(selected, key) is null)
            return new(EventReplyStatus.NoReceiver);
        if (options.StartWithoutReply)
        {
            var admission = await ingress.SendAsync(tenant, target, options.EventId, kind, input, null, cancellationToken);
            return admission.Outcome == Contract.AdmissionOutcome.Refused
                ? Refused(admission.Reason, admission.RetryAfter, admission.Actor?.Id)
                : new(EventReplyStatus.Accepted, RunId: admission.Actor?.Id);
        }

        var reply = await ingress.RequestAsync(tenant, target, options.EventId, kind, input, null,
            new(null, options.Deadline.ToUnixTimeMilliseconds(), options.ReplyBeforeCommit), cancellationToken);
        return DescribeReply(reply);
    }

    private async ValueTask<EventReply> RequestInMemoryAsync(EngineServedSlot slot, ActorCore.StartSpec start, RequestOptions options,
        CancellationToken cancellationToken)
    {
        if (!await runtime.IsCurrentAsync(slot, cancellationToken)) return new(EventReplyStatus.NoReceiver);
        if (options.StartWithoutReply)
        {
            // The run outlives this request. A start that no owner took is known at once.
            var run = runtime.StartInlinePublishedAsync(options.EventId, start, slot.Workflow, CancellationToken.None).AsTask();
            return run.IsCompleted && await run is { Disposition: InlineStartDisposition.Unavailable or InlineStartDisposition.Refused } refused
                ? DescribeUnanswered(refused) : new(EventReplyStatus.Accepted);
        }
        var held = await runtime.StartInlineHeldPublishedAsync(options.EventId, start, slot.Workflow, options.Deadline, cancellationToken);
        return held.Reply is { } reply ? DescribeReply(reply with { Actor = held.Start.Actor }) : DescribeUnanswered(held.Start);
    }

    private static EventReply DescribeUnanswered(InlineStartOutcome outcome) => outcome.Disposition switch
    {
        InlineStartDisposition.Unavailable => Refused(outcome.RefusalReason ?? Contract.RefusalReason.NodeBusy,
            outcome.RetryAfter ?? TimeSpan.FromSeconds(1), runId: null),
        InlineStartDisposition.Refused => Refused(outcome.RefusalReason, outcome.RetryAfter, runId: null),
        InlineStartDisposition.Volatile => new(EventReplyStatus.Ended, RunStatus: DescribeStatus(outcome.Status)),
        _ => new(EventReplyStatus.HostLost, RunId: outcome.Actor?.Id)
    };

    private static EventRunStatus? DescribeStatus(ActorCore.ActorStatus? status) => status switch
    {
        ActorCore.ActorStatus.Finished => EventRunStatus.Finished,
        ActorCore.ActorStatus.Faulted => EventRunStatus.Faulted,
        ActorCore.ActorStatus.Cancelled => EventRunStatus.Cancelled,
        _ => null
    };

    internal static EventReply DescribeReply(Contract.Reply reply)
    {
        var runId = reply.Actor?.Id;
        if (reply.RefusalReason is Contract.RefusalReason.TargetMismatch or Contract.RefusalReason.AlreadyRunning ||
            reply is { RetryAfter: not null, RefusalReason: Contract.RefusalReason.RateLimited or
                Contract.RefusalReason.NodeBusy or Contract.RefusalReason.InboxFull })
            return Refused(reply.RefusalReason, reply.RetryAfter, runId);
        if (reply.Error is { } error)
            return new(error switch
            {
                "no waiter" or "missing" => EventReplyStatus.NoReceiver,
                "timeout" => EventReplyStatus.TimedOut,
                "lost" => EventReplyStatus.HostLost,
                _ => EventReplyStatus.Refused
            }, RunId: runId);

        if (reply.RefusalReason is { } refusal)
            return Refused(refusal, reply.RetryAfter, runId);

        var status = DescribeStatus(reply.Status);
        return reply.Channel is not null && status != EventRunStatus.Faulted
            ? new(EventReplyStatus.Replied, JsonSerializer.SerializeToElement(reply.Item), runId)
            : new(EventReplyStatus.Ended, RunId: runId, RunStatus: status);
    }

    private static EventReply Refused(Contract.RefusalReason? reason, TimeSpan? retryAfter, string? runId) =>
        reason == Contract.RefusalReason.TargetMismatch
            ? new(EventReplyStatus.NoReceiver)
            : new(EventReplyStatus.Refused, RunId: runId, Refusal: reason switch
            {
                Contract.RefusalReason.RateLimited => EventRefusal.RateLimited,
                Contract.RefusalReason.NodeBusy => EventRefusal.Busy,
                Contract.RefusalReason.InboxFull => EventRefusal.InboxFull,
                Contract.RefusalReason.AlreadyRunning => EventRefusal.AlreadyRunning,
                _ => null
            }, RetryAfter: retryAfter);

    private void RequireRegistered(string key)
    {
        if (keys.Find(key) is null)
            throw new ArgumentException($"The event key must use a registered namespace, fit within {ActivityKeyRegistry.MaxKeyBytes} UTF-8 bytes and not end with a space.", nameof(key));
    }
}
