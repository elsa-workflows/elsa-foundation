namespace Kernel.Durable;

internal sealed record RootJobCompletion(Message Original, Message Result, long? PublishedAt = null);
internal sealed record ParkedRootJobCompletion(long Revision, RootJobCompletion Completion);

/// <summary>Checks the private job envelopes against the exact generated root and job generation.</summary>
internal static class RootJobTicket
{
    internal static JobTicket? Read(Message message, string actor, string model, bool timed = false)
    {
        var ticket = ReadExact(message, actor, model);
        if (ticket is null || ticket.DeferredBudget is not null ||
            (timed ? ticket.Deadline is not > 0 || ticket.Timer != DurableTurn.FoundationJobDeadlineId(actor, 1, message.JobGeneration)
                : ticket.Deadline is not null || ticket.Timer is not null)) return null;
        return ticket;
    }

    internal static JobTicket? ReadDeferred(Message message, string actor, string model) =>
        ReadExact(message, actor, model) is { Deadline: null, Timer: null, DeferredBudget: > 0 } ticket ? ticket : null;

    private static JobTicket? ReadExact(Message message, string actor, string model)
    {
        if (message is not { Kind: Kinds.Job, JobGeneration: >= 0 and < long.MaxValue, Payload: { } payload } ||
            Json.Read<JobTicket>(payload) is not { Key.Length: > 0 } ticket || ticket.Model != model) return null;

        var key = InboxKey.Ticket(actor, ticket.Key, 1, message.JobGeneration);
        var expected = (new Message(key.Id, new(actor), Kinds.Job, payload, actor, TargetCreation: 1, SenderCreation: 1)
            { JobGeneration = message.JobGeneration }).WithInboxScope(key.Scope);
        return message.WithoutTicketAuthority() == expected ? ticket : null;
    }

    internal static Message Deadline(string actor, JobTicket ticket) =>
        new Message(ticket.Timer!, new(actor), Kinds.JobDeadline, Json.Write(new JobDeadline(ticket.Key)), actor,
            Due: ticket.Deadline, TargetCreation: 1, SenderCreation: 1).AsIssued();

    internal static Message Deadline(string actor, string key, long generation, long due) =>
        new Message(DurableTurn.FoundationJobDeadlineId(actor, 1, generation), new(actor), Kinds.JobDeadline,
            Json.Write(new JobDeadline(key)), actor, Due: due, TargetCreation: 1, SenderCreation: 1).AsIssued();

    internal static Message RecordedResult(string actor, string key, long generation, string payload)
    {
        var address = InboxKey.JobResult(actor, key, 1, generation);
        return (new Message(address.Id, new(actor), Kinds.JobFinished, payload, actor, TargetCreation: 1, SenderCreation: 1)
            { FoundationJobResult = true, JobGeneration = generation }).WithInboxScope(address.Scope);
    }

    internal static bool IsRecordedResult(Message message, InstanceRow row) =>
        message is { FoundationJobResult: true, Kind: Kinds.JobFinished, Payload: not null } &&
        message.Read<JobFinished>() is { Key.Length: > 0 } result && JobRegistry.Generation(row, result.Key) == message.JobGeneration &&
        message == RecordedResult(row.Id, result.Key, message.JobGeneration, message.Payload);

    internal static bool StartsTimedPair(IReadOnlyList<Message> sends, string actor, string model) =>
        sends is [var deadline, var ticket] && IsTimedPair(deadline, ticket, actor, model);

    internal static bool StartsTimedJobs(IReadOnlyList<Message> sends, string actor, string model, bool allowMultiple)
    {
        if (!allowMultiple) return StartsTimedPair(sends, actor, model);
        if (sends.Count == 0 || sends.Count % 2 != 0) return false;
        for (var index = 0; index < sends.Count; index += 2)
            if (!IsTimedPair(sends[index], sends[index + 1], actor, model)) return false;
        return true;
    }

    private static bool IsTimedPair(Message deadline, Message ticket, string actor, string model) =>
        deadline.HasIssuedTicket && ticket.HasIssuedTicket && Read(ticket, actor, model, timed: true) is { } job &&
        deadline.WithoutTicketAuthority() == Deadline(actor, job);

    internal static bool IsTimedSend(Message message) => message.Kind is Kinds.Job or Kinds.JobDeadline or Kinds.JobFinished;

    internal static bool IsCompletion(Delivery delivery, InstanceRow row, bool timed = false, bool allowVolatile = false) =>
        (allowVolatile || delivery.Durable) && delivery is { IsWorkerJobCompletion: true, Original: { } original } &&
        Read(original, row.Id, row.Model, timed) is { } ticket &&
        JobRegistry.Generation(row, ticket.Key) == original.JobGeneration &&
        MatchesCompletion(original, delivery.Message, ticket.Key);

    internal static bool MatchesCompletion(Message original, Message completion, string key) =>
        completion.Kind == Kinds.JobFinished && completion.Payload is not null &&
        completion.WithoutTicketAuthority() == (original with { Kind = Kinds.JobFinished, Payload = completion.Payload }).WithoutTicketAuthority() &&
        completion.Read<JobFinished>() is { Key: var completed } && completed == key;
}
