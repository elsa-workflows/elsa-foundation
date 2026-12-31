using System.Threading.Channels;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Durable;

[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public enum HeldRootAdmission { Accepted, Duplicate, Refused, Expired, NoWaiter }

[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public static class HeldRootAdmissions
{
    /// <summary>What an admission means to the caller that waits for it. Without an admission the caller was too late.</summary>
    public static HeldRootAdmission ForCaller(this ActorCore.Admission? admission) => admission?.Outcome switch
    {
        null => HeldRootAdmission.Expired,
        ActorCore.AdmissionOutcome.Accepted => HeldRootAdmission.Accepted,
        ActorCore.AdmissionOutcome.Duplicate => HeldRootAdmission.Duplicate,
        _ => HeldRootAdmission.Refused
    };
}

[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record HeldRootRequest
{
    internal HeldRootRequest(string Tenant, string Node, Request Caller, bool ReleaseBeforeCommit, TimeSpan? KeepFor) =>
        (this.Tenant, this.Node, this.Caller, this.ReleaseBeforeCommit, this.KeepFor) = (Tenant, Node, Caller, ReleaseBeforeCommit, KeepFor);
    public string Tenant { get; }
    internal string Node { get; }
    internal Request Caller { get; }
    internal bool ReleaseBeforeCommit { get; }
    public TimeSpan? KeepFor { get; }
    public Admissions.HeldReply Route => new(Address, Deadline);
    public string Operation => Caller.Id;
    public long Deadline => Caller.Deadline;
    public void ExpectEventRecipients(int count) => Caller.ExpectEventRecipients(count);
    public bool SingleWait { get; init; }
    public ActorCore.ActorRef? Receiver { get; set; }
    public bool IsOpen => Caller.Tenant == Tenant && !Caller.Done;
    internal string Address => Caller.ReplyAddress(Node, ReleaseBeforeCommit);

    public string EventAddress(int recipient) =>
        ReplyTo.Of(Node, Caller.EventRegistration(recipient), Caller.Deadline, ReleaseBeforeCommit);
}

[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public interface IHeldRootAdmission
{
    ValueTask<long> ReadClockAsync(CancellationToken token);
    /// <summary>Throws <see cref="RootAdmissionRefused"/> for a start that is refused on arrival, without any work in the database.</summary>
    void RequireRoomForStart(string tenant, StartSpec start);
    Task<string?> StartAsync(HeldRootRequest request, StartSpec spec, CancellationToken token);
    Task<HeldRootAdmission> SendAsync(HeldRootRequest request, string reference, string kind, string? payload, CancellationToken token);
    Task<HeldRootAdmission> PublishAsync(HeldRootRequest request, string key, string? payload, CancellationToken token);
    ValueTask<ActorCore.ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token);
}

[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class HeldRootRequests : IReplyTransport
{
    private readonly IHeldRootAdmission admission;
    private readonly string node;
    private readonly string? startType;
    private readonly Requests requests = new();
    // Replies in the order the owner sent them: a turn's response goes out before its end, and the caller takes the first.
    private readonly Channel<Reply> arrivals = Channel.CreateUnbounded<Reply>(new() { SingleReader = true });
    private DeadlineClock clock;
    private int delivering;

    public HeldRootRequests(IHeldRootAdmission admission, string node, string? startType)
    {
        (this.admission, this.node, this.startType) = (admission, node, startType);
        clock = new(admission.ReadClockAsync, TimeProvider.System);
    }

    internal Requests Pending => requests;
    public HeldOperatorRequests Operators => new(requests);

    public async ValueTask<bool> ReceiveAsync(string destination, Reply reply, CancellationToken stop)
    {
        if (destination != node) return false;
        return requests.TryReceive(reply, (await clock.ReadAsync(requests.DeadlineOf(reply.Request) ?? 0, stop)).Latest);
    }

    /// <summary>
    /// Delivers an owner's replies to the callers they address, in the order the owner sent them, each checked against
    /// database time on arrival: one reader drains what has arrived, reads the time at most once, and hands the batch over in order.
    /// A batch whose time cannot be read is kept and retried, ahead of later replies. Not durable, as the transport is not:
    /// replies still waiting when the process ends are lost, and their callers with them.
    /// </summary>
    public void Send(string destination, Reply reply)
    {
        if (destination != node) return;
        arrivals.Writer.TryWrite(reply);
        if (Interlocked.Exchange(ref delivering, 1) == 0) _ = Task.Run(DeliverAsync);
    }

    /// <summary>Replaces the source of database time, and forgets what the source before it said. For a check with a clock that fails.</summary>
    public Func<CancellationToken, ValueTask<long>> ReplyClock { set => Volatile.Write(ref clock, new(value, TimeProvider.System)); }

    private async Task DeliverAsync()
    {
        var batch = new List<Reply>();
        var backoff = TimeSpan.FromMilliseconds(25);
        while (true)
        {
            while (arrivals.Reader.TryRead(out var next)) batch.Add(next);
            if (batch.Count == 0)
            {
                // A full fence: Send writes and then exchanges the flag, so a reply written after the drain is seen here or
                // by the reader that Send starts.
                Interlocked.Exchange(ref delivering, 0);
                if (!arrivals.Reader.TryPeek(out _) || Interlocked.Exchange(ref delivering, 1) == 1) return;
                continue;
            }
            long receivedAt;
            try { receivedAt = (await clock.ReadAsync(batch.Min(reply => requests.DeadlineOf(reply.Request)) ?? long.MaxValue, CancellationToken.None)).Latest; }
            catch (Exception)
            {
                // The batch stays, ahead of whatever arrives meanwhile, and is delivered once the time can be read: no
                // later reply (a turn's end) overtakes an earlier one (its response). A caller past its deadline then ends
                // with a timeout on arrival.
                batch.RemoveAll(reply => requests.DeadlineOf(reply.Request) is null);
                if (batch.Count == 0)
                {
                    backoff = TimeSpan.FromMilliseconds(25);
                    continue;
                }
                await Task.Delay(backoff);
                backoff = TimeSpan.FromMilliseconds(Math.Min(backoff.TotalMilliseconds * 2, 1_000));
                continue;
            }
            backoff = TimeSpan.FromMilliseconds(25);
            foreach (var reply in batch) requests.TryReceive(reply, receivedAt);
            batch.Clear();
        }
    }

    public async ValueTask<ActorCore.Reply> RequestAsync(ActorCore.BoundScope scope, ActorCore.Target target,
        string id, string kind, string? payload, ActorCore.AddOptions? add, ActorCore.RequestOptions request, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(request);
        stop.ThrowIfCancellationRequested();
        if (add?.DueAt is not null) return new(null, null, Error: "requests cannot set a due time");
        if (request.Inline || request.Ambient is not null && target is not ActorCore.Target.Event)
            throw new NotSupportedException("This held reply edge supports Ambient only for public Event requests and cannot run an inline turn.");
        StartSpec? spec = null;
        switch (target)
        {
            case ActorCore.Target.Ref or ActorCore.Target.Event:
                break;
            case ActorCore.Target.Start start:
                if (startType is null)
                    throw new NotSupportedException("This edge starts no roots: open it with the actor type it starts.");
                // A start this edge does not run: another type, an ephemeral spec, a payload beside the spec.
                if (kind != ActorCore.Kinds.Start || payload is not null || start.Spec.Type != startType || start.Spec.Ephemeral ||
                    !Enum.IsDefined(start.Spec.History) || !FoundationMetadataLimits.IsOutsideMessageId(id))
                    return new(null, null, Error: "missing");
                // The start keeps its birth labels (#6350): a published route's birth records its executable.
                if (!StartLabels.TryEncode(start.Spec.Labels, out var labels)) return new(null, null, Error: "missing");
                spec = StartSpec.ForRoot(start.Spec, labels);
                // Before the wait opens, which reads the database's clock.
                try { admission.RequireRoomForStart(scope.Tenant, spec); }
                catch (RootAdmissionRefused refusal) { return refusal.Reply; }
                break;
            default:
                throw new NotSupportedException("The held reply edge does not support this request target.");
        }

        ActorCore.ActorRef? actor = target is ActorCore.Target.Ref exact ? exact.Actor : null;
        var reply = await HoldAsync(scope, id, request, add?.KeepFor, IssueAsync, ReadStatusAsync, stop);
        // An early response can arrive before the actor has a readable checkpoint.
        if (target is ActorCore.Target.Event { SingleWait: true })
            return reply with { Actor = actor };
        return spec is not null && !request.ReleaseBeforeCommit && reply.Error is null ? reply with { Actor = actor } : reply;

        async Task<ActorCore.Reply?> IssueAsync(HeldRootRequest caller, CancellationToken token)
        {
            if (spec is not null)
            {
                string? started;
                try { started = await admission.StartAsync(caller, spec, token); }
                catch (MetadataLimitExceeded) { return new(null, null, Error: "missing"); }
                if (started is null) return new(null, null, Error: "timeout");
                actor = new ActorCore.ActorRef(started);
            }
            else
            {
                HeldRootAdmission result;
                if (target is ActorCore.Target.Event publish)
                {
                    caller = caller with { SingleWait = publish.SingleWait };
                    result = await admission.PublishAsync(caller, publish.CorrelationKey, payload, token);
                    actor = caller.Receiver;
                }
                else result = await admission.SendAsync(caller, actor!.Value.Id, kind, payload, token);
                if (result == HeldRootAdmission.Expired) return new(null, null, Error: "timeout");
                if (result == HeldRootAdmission.Refused) return new(null, null, Error: "missing");
                if (result == HeldRootAdmission.NoWaiter) return new(null, null, Error: "no waiter");
                if (target is ActorCore.Target.Event && result == HeldRootAdmission.Duplicate) return new(null, null, Error: "repeat");
            }
            // A duplicate does not attach this new registration to an earlier operation.
            return null;
        }

        ValueTask<ActorCore.ActorStatus?> ReadStatusAsync(CancellationToken token) =>
            actor is { } targetActor ? admission.ReadStatusAsync(scope.Tenant, targetActor.Id, token) : ValueTask.FromResult<ActorCore.ActorStatus?>(null);
    }

    public async ValueTask<ActorCore.Reply> RequestOperatorAsync(ActorCore.BoundScope scope, string id,
        ActorCore.RequestOptions request, TimeSpan? keepFor, Func<HeldRootRequest, CancellationToken, Task<ActorCore.Admission?>> issue,
        Func<CancellationToken, ValueTask<ActorCore.ActorStatus?>> observeStatus, CancellationToken stop)
    {
        var admitted = false;
        return await HoldAsync(scope, id, request, keepFor, IssueAsync, ReadStatusAsync, stop);

        async Task<ActorCore.Reply?> IssueAsync(HeldRootRequest caller, CancellationToken token)
        {
            var result = await issue(caller, token);
            admitted = result?.Outcome == ActorCore.AdmissionOutcome.Accepted;
            return result?.Outcome switch
            {
                ActorCore.AdmissionOutcome.Accepted => null,
                ActorCore.AdmissionOutcome.Duplicate => new(null, null, Error: "repeat"),
                null => new(null, null, Error: "timeout"),
                _ => new(null, null, Error: result.Reason switch
                {
                    ActorCore.RefusalReason.StaleSelection => "stale selection",
                    ActorCore.RefusalReason.TargetMismatch => "target",
                    ActorCore.RefusalReason.NodeBusy => "operator reply capacity",
                    _ => "missing"
                })
            };
        }

        ValueTask<ActorCore.ActorStatus?> ReadStatusAsync(CancellationToken token) =>
            admitted ? observeStatus(token) : ValueTask.FromResult<ActorCore.ActorStatus?>(null);
    }

    internal ValueTask<ActorCore.Reply> HoldInlineStartAsync(ActorCore.BoundScope scope, string id, long deadline,
        Func<HeldRootRequest, CancellationToken, Task<ActorCore.Reply?>> issue, CancellationToken token) =>
        HoldAsync(scope, id, new(null, deadline), null, issue, _ => ValueTask.FromResult<ActorCore.ActorStatus?>(null), token);

    private async ValueTask<ActorCore.Reply> HoldAsync(ActorCore.BoundScope scope, string id, ActorCore.RequestOptions request,
        TimeSpan? keepFor, Func<HeldRootRequest, CancellationToken, Task<ActorCore.Reply?>> issue,
        Func<CancellationToken, ValueTask<ActorCore.ActorStatus?>> readStatus, CancellationToken stop)
    {
        var now = await clock.ReadAsync(request.Deadline, stop);
        if (request.Deadline <= now.Latest) return await TimeoutAsync();
        var untilDeadline = (decimal)request.Deadline - now.Earliest;

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stop);
        if (untilDeadline <= uint.MaxValue - 1)
            budget.CancelAfter(TimeSpan.FromMilliseconds((double)untilDeadline));
        var token = budget.Token;
        var waiting = requests.OpenBound(id, request.Deadline, scope.Tenant, request.Ambient);
        var caller = new HeldRootRequest(scope.Tenant, node, waiting, request.ReleaseBeforeCommit, keepFor);
        try
        {
            if (await issue(caller, token) is { } immediate)
                return immediate.Error == "timeout" ? await TimeoutAsync() : immediate;

            var completion = requests.CompletionOf(waiting);
            while (!completion.IsCompleted)
            {
                var remaining = (decimal)waiting.Deadline - (await clock.ReadAsync(waiting.Deadline, token)).Latest;
                if (remaining <= 0)
                {
                    requests.Timeout(waiting);
                    break;
                }

                try { await completion.WaitAsync(TimeSpan.FromMilliseconds((double)Math.Min(remaining, 1000)), token); }
                catch (TimeoutException) { } // Re-read database time before deciding the deadline.
            }

            return await PresentAsync(await completion.WaitAsync(token));
        }
        catch (RootAdmissionRefused refusal)
        {
            return refusal.Reply;
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !stop.IsCancellationRequested)
        {
            requests.Timeout(waiting);
            return await PresentAsync(await requests.CompletionOf(waiting));
        }
        finally
        {
            requests.Disconnect(waiting);
        }

        async ValueTask<ActorCore.Reply> TimeoutAsync() => new(null, null, await readStatus(stop), "timeout");

        ValueTask<ActorCore.Reply> PresentAsync(Reply reply) => reply.Error == "timeout"
            ? TimeoutAsync()
            : ValueTask.FromResult(Present(reply));
    }

    // An owner's answer as the caller sees it; a creation refusal names its reason (as the in-memory foundation's does).
    private static ActorCore.Reply Present(Reply reply)
    {
        if (reply.Item is CreationResult refusal)
            return new(null, refusal.OwningOperation, Error: refusal.Result switch
            {
                "StaleSelection" => "stale selection",
                "TargetMismatch" => "target",
                "InvalidRetrySelection" => "invalid retry selection",
                "ResolutionOpen" => "resolution open",
                "InProgress" => "in progress",
                "ResolutionUnavailable" => "resolution unavailable",
                "NotEligible" => "not eligible",
                "Protected" => "protected",
                "Parked" => "parked",
                "WorkOutstanding" => "work outstanding",
                "ProtectionUnavailable" => "protection unavailable",
                "OperatorUnavailable" => "operator unavailable",
                _ => "missing"
            });
        return new(reply.Channel, reply.Item, (ActorCore.ActorStatus?)reply.Status, reply.Error);
    }
}
