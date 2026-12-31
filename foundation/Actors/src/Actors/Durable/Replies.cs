using System.Globalization;
using Elsa.Actors.Storage;
using Elsa.Actors.Partitions;

namespace Elsa.Actors.Durable;

/// <summary>
/// What an owner sends to a caller that waits: an item a turn emitted, or the end of the observation. <c>Key</c> is the
/// same however often it is sent. An end has no channel: the instance's status, or an error ("lost", "missing").
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record Reply(string Request, string Key, string? Channel, object? Item, InstanceStatus? Status = null, string? Error = null)
{
    /// <summary>The bound tenant of the delivery that supplied the route. Legacy replies leave it empty.</summary>
    public string? Tenant { get; init; }
}

internal readonly record struct LiveReplyRoute(string Address, string? Tenant);
// A held caller whose command or direct input was still pending when its root was retired (#5756): answered "missing".
internal readonly record struct RetiredReply(string Occurrence, LiveReplyRoute Route);

/// <summary>
/// The runtime's transport between nodes for live output. Not durable: a reply may be dropped, delayed or delivered
/// twice. Between the workers of one process it is a call. It rides on the runtime's transport between nodes, but it carries
/// layer 2's replies, so its contract is declared here.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public interface IReplyTransport
{
    void Send(string node, Reply reply);
}

/// <summary>
/// A reply address: the node that holds the request, the request's deadline, and the request's id there. It rides on a
/// message as <c>ReplyTo</c>. The deadline is absolute, in database milliseconds, and computed from the request start plus the route's timeout
/// (decision 6 of 12 November): after it the owner sends this caller nothing and lets go of the instance, which the
/// caller no longer pins in memory. <c>beforeCommit</c> is a route's opt-out of the owner's default of 12
/// November (output is released after the commit of the turn that wrote it): this caller gets a turn's output when the
/// turn ends.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public static class ReplyTo
{
    private const string Early = "|early";

    /// <summary>Whether <paramref name="node"/> can stand in an address.</summary>
    internal static bool IsNode(string node) => !string.IsNullOrWhiteSpace(node) && node.Length <= 256 &&
        !node.Contains('|') && !node.Contains('\0') && !DurableKeyJson.HasUnpairedSurrogate(node);

    public static string Of(string node, string request, long deadline, bool beforeCommit = false) => $"{node}|{deadline}|{request}{(beforeCommit ? Early : "")}";

    public static (string Node, string Request, long Deadline, bool BeforeCommit) Parse(string address)
    {
        var early = address.EndsWith(Early, StringComparison.Ordinal);
        if (early) address = address[..^Early.Length];
        var (node, rest) = address.IndexOf('|') is var at and >= 0 ? (address[..at], address[(at + 1)..]) : ("", "");
        var cut = rest.IndexOf('|');
        return cut < 0 || !long.TryParse(rest[..cut], out var deadline) ? default : (node, rest[(cut + 1)..], deadline, early);
    }
}

/// <summary>
/// One caller's wait: an HTTP request, say. It ends once, with the first response, the first end, or its deadline, and
/// ignores whatever arrives after that, so neither a duplicate nor a late reply can give it a second answer.
/// </summary>
internal sealed class Request(string id, long deadline)
{
    internal const char EventRecipientSeparator = '~';
    public const string Response = "response";      // the channel whose first item answers the request

    public string Id { get; } = id;
    /// <summary>The opaque transport key for this one registration. Local display IDs may be reused.</summary>
    public string Registration { get; internal init; } = id;
    public string ReplyAddress(string node, bool beforeCommit = false) => ReplyTo.Of(node, Registration, Deadline, beforeCommit);
    public long Deadline => deadline;
    public bool Done { get; private set; }
    /// <summary>The actual carrier accepted on the response channel, retained with this registration.</summary>
    public Reply? AcceptedResponse { get; private set; }
    public object? Answer => AcceptedResponse?.Item;
    public InstanceStatus? Status { get; private set; }
    public string? Error { get; private set; }
    public int Responses { get; private set; }      // accepted; for tests
    public int Ends { get; private set; }

    internal bool AnyOutput { get; init; }
    internal string? Tenant { get; init; }
    internal object? Ambient { get; init; }
    private readonly HashSet<InboxKey> _ambientDeliveries = [];
    private HashSet<int>? _ambientEventRecipients;
    private TaskCompletionSource<Reply>? _completion;
    private int _eventRecipientCount;
    private HashSet<int>? _endedEventRecipients;
    private Reply? _firstEventEnd;

    internal int EventRecipientCount => Volatile.Read(ref _eventRecipientCount);

    // Event admission binds the exact count before its transaction makes any of the aliases deliverable.
    internal void ExpectEventRecipients(int count) => Volatile.Write(ref _eventRecipientCount, count);

    // All of an Event recipient's turns share one local Ambient claim.
    internal bool ClaimAmbient(InboxKey delivery, int? eventRecipient) => eventRecipient is { } index
        ? (_ambientEventRecipients ??= []).Add(index)
        : _ambientDeliveries.Add(delivery);

    internal string EventRegistration(int recipient) =>
        FormattableString.Invariant($"{Registration}{EventRecipientSeparator}{recipient}");

    internal static int EventRecipientSeparatorIndex(string registration, out int recipient)
    {
        var separator = registration.LastIndexOf(EventRecipientSeparator);
        recipient = -1;
        return separator > 0 &&
            int.TryParse(registration.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out recipient)
            ? separator : -1;
    }

    internal Task<Reply> Completion() => Done
        ? Task.FromResult(AcceptedResponse ?? new Reply(Registration, Key: "", Channel: null, Item: null, Status: Status, Error: Error))
        : (_completion ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    internal void Receive(Reply reply, bool again, int? eventRecipient = null)
    {
        if (Done && !again) return;
        if (reply.Channel == Response || AnyOutput && reply.Channel is not null)
            (AcceptedResponse, Responses, Done) = (reply, Responses + 1, true);
        else if (reply.Channel is null)
        {
            if (eventRecipient is { } recipient)
            {
                _firstEventEnd ??= reply;
                if (!(_endedEventRecipients ??= []).Add(recipient) || _endedEventRecipients.Count < EventRecipientCount) return;
                reply = _firstEventEnd;
            }
            (Status, Error, Ends, Done) = (reply.Status, reply.Error, Ends + 1, true);
        }
        else return;
        _completion?.TrySetResult(reply);
    }

    internal void End(string error)
    {
        if (Done) return;
        (Error, Ends, Done) = (error, Ends + 1, true);
        _completion?.TrySetResult(new Reply(Registration, "", null, null, Error: error));
    }
}

/// <summary>The open requests of one process. The host gives it what the transport brings and calls <see cref="Expire"/> as time passes.</summary>
internal sealed class Requests
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Request> _open = new(StringComparer.Ordinal);
    private readonly string _incarnation;
    private readonly Flaw _flaws;
    private long _next;
    private long _rejectedTenantReplies;

    public long RejectedTenantReplies => Interlocked.Read(ref _rejectedTenantReplies);

    public Requests(Flaw flaws = Flaw.None) : this(Guid.NewGuid().ToString("N"), flaws) { }

    /// <summary>A host with its own unique process incarnation can supply it explicitly, including for deterministic replay.</summary>
    public Requests(string processIncarnation, Flaw flaws = Flaw.None) => (_incarnation, _flaws) = (processIncarnation, flaws);

    public IReadOnlyCollection<Request> All { get { lock (_gate) return _open.Values.ToArray(); } }

    internal bool HasOpen { get { lock (_gate) return _open.Count > 0; } }

    /// <summary>The deadline of the request that this reply is for. Null when that request is no longer open.</summary>
    internal long? DeadlineOf(string registration)
    {
        lock (_gate) return FindReplyRecipient(registration, out _)?.Deadline;
    }

    private Request? FindReplyRecipient(string registration, out int? eventRecipient)
    {
        eventRecipient = null;
        if (_open.TryGetValue(registration, out var single)) return single.EventRecipientCount == 0 ? single : null;
        var separator = Request.EventRecipientSeparatorIndex(registration, out var recipient);
        if (separator < 0 || !_open.TryGetValue(registration[..separator], out var group) || recipient >= group.EventRecipientCount)
            return null;
        eventRecipient = recipient;
        return group;
    }

    public Request Open(string id, long deadline) => Open(id, deadline, false);

    internal Request OpenBound(string id, long deadline, string tenant, object? ambient) => Open(id, deadline, true, tenant, ambient);

    private Request Open(string id, long deadline, bool anyOutput, string? tenant = null, object? ambient = null)
    {
        lock (_gate)
        {
            var request = new Request(id, deadline)
            {
                Registration = $"r{_incarnation}:{checked(++_next)}",
                AnyOutput = anyOutput, Tenant = tenant, Ambient = ambient
            };
            _open.Add(request.Registration, request);
            return request;
        }
    }

    internal object? TakeLocalAmbient(string address, string node, string tenant, long now, InboxKey delivery)
    {
        var route = ReplyTo.Parse(address);
        if (route.Node != node || route.Deadline <= now) return null;
        lock (_gate)
        {
            if (FindReplyRecipient(route.Request, out var recipient) is not { Done: false, Ambient: { } ambient } request ||
                request.Tenant != tenant || request.Deadline != route.Deadline)
                return null;
            return request.ClaimAmbient(delivery, recipient) ? ambient : null;
        }
    }

    internal Task<Reply> CompletionOf(Request request)
    {
        lock (_gate) return request.Completion();
    }

    public bool IsOpen(Request request)
    {
        lock (_gate) return !request.Done && ReferenceEquals(_open.GetValueOrDefault(request.Registration), request);
    }

    public void Receive(Reply reply) => TryReceive(reply);

    /// <summary>Whether this delivery completed its addressed open registration.</summary>
    public bool TryReceive(Reply reply) => TryReceive(reply, null);

    // The receiving edge can supply its authoritative arrival observation for a deadline-bound route.
    internal bool TryReceive(Reply reply, long? receivedAt)
    {
        lock (_gate)
        {
            if (FindReplyRecipient(reply.Request, out var eventRecipient) is not { } request) return false;
            if (!string.Equals(request.Tenant, reply.Tenant, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _rejectedTenantReplies);
                return false;
            }
            if (receivedAt >= request.Deadline && (_flaws & Flaw.NoDeadline) == 0)
            {
                request.End("timeout");
                _open.Remove(request.Registration);
                return false;
            }

            var wasOpen = !request.Done;
            var again = (_flaws & Flaw.ReplyTwice) != 0;
            request.Receive(reply, again, eventRecipient);
            if (request.Done && !again) _open.Remove(request.Registration);
            return wasOpen && request.Done;
        }
    }

    /// <summary>A caller never waits for ever: past its deadline it gets a timeout, whatever happens to the instance.</summary>
    public void Expire(long now)
    {
        if ((_flaws & Flaw.NoDeadline) != 0) return;
        lock (_gate)
            foreach (var (key, request) in _open)
                if (now >= request.Deadline) { request.End("timeout"); _open.Remove(key); }
    }

    /// <summary>Disconnect only the caller holding this registration, even when names overlap.</summary>
    public void Disconnect(Request request) => End(request, "disconnected");

    /// <summary>This caller stopped waiting for its pump. Other callers still own their deadlines.</summary>
    public void Timeout(Request request) => End(request, "timeout");

    private void End(Request request, string reason)
    {
        lock (_gate)
            if (ReferenceEquals(_open.GetValueOrDefault(request.Registration), request))
            {
                request.End(reason);
                _open.Remove(request.Registration);
            }
    }

    /// <summary>Compatibility for hosts addressing a unique live local name.</summary>
    public void Disconnect(string id)
    {
        lock (_gate)
        {
            Request? found = null;
            foreach (var request in _open.Values)
                if (!request.Done && request.Id == id)
                {
                    if (found is not null) return;
                    found = request;
                }
            if (found is not null) Disconnect(found);
        }
    }
}
