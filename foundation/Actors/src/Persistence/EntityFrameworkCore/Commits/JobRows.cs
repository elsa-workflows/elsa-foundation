using System.Globalization;
using System.Security.Cryptography;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// Encodes and decodes the inbox rows by which a workflow waits for a background job: the job's ticket, its deadline and its result. A row
/// whose columns or id do not fit is refused with <see cref="RootShapeRefusal"/>; a damaged payload fails as its JSON does.
/// </summary>
internal static class JobRows
{
    internal const long Scope = -7;

    /// <summary>The workflow whose job ticket or job result has <paramref name="key"/>, or null when the key is neither.</summary>
    internal static string? Actor(InboxKey key)
    {
        if (!key.HasIssuedOrigin || key.Scope <= 0 || key.Match is not null || !key.Id.StartsWith('c')) return null;
        var split = key.Id.IndexOf('_');
        if (split < 2 || !int.TryParse(key.Id.AsSpan(1, split - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
            length <= 0 || length > key.Id.Length - split - 1) return null;
        var actor = key.Id.Substring(split + 1, length);
        var origin = CreationAddress.Origin(actor, 1);
        return key.Scope == origin.Length + 1 && key.Id.StartsWith(origin + "!", StringComparison.Ordinal) ? actor : null;
    }

    /// <summary>The workflow whose job deadline has <paramref name="key"/>, or null when the key is not one of a job deadline.</summary>
    internal static string? DeadlineActor(InboxKey key)
    {
        if (key.Scope != -1 || key.Match is not null || !key.Id.StartsWith('c')) return null;
        var split = key.Id.IndexOf('_');
        if (split < 2 || !int.TryParse(key.Id.AsSpan(1, split - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
            length <= 0 || length > key.Id.Length - split - 1) return null;
        var actor = key.Id.Substring(split + 1, length);
        var prefix = CreationAddress.Origin(actor, 1) + "#job-deadline:";
        return key.Id.StartsWith(prefix, StringComparison.Ordinal) &&
            long.TryParse(key.Id.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var generation) &&
            key.Id == JobDeadline.TimerId(actor, 1, generation) ? actor : null;
    }

    /// <summary>The id of the row that holds the message with <paramref name="key"/>.</summary>
    internal static string RowId(InboxKey key) =>
        Convert.ToHexString(SHA256.HashData(DurableKeyJson.CodeUnits(key.Id)));

    /// <summary>
    /// The rows of <paramref name="sends"/>, in their order. A deadline that stands directly before its ticket takes the ticket's generation.
    /// </summary>
    internal static Message[] Encode(IReadOnlyList<Message> sends)
    {
        var encoded = new Message[sends.Count];
        for (var index = 0; index < sends.Count; index++)
        {
            var message = sends[index];
            // The deadline envelope uses the generation from its paired ticket.
            var pairedDeadline = message.Kind == Kinds.JobDeadline && index + 1 < sends.Count && sends[index + 1].Kind == Kinds.Job;
            encoded[index] = EncodeOne(message, pairedDeadline ? sends[index + 1].JobGeneration : message.JobGeneration);
        }
        return encoded;
    }

    private static Message EncodeOne(Message message, long generation) =>
        (new Message(RowId(message.InboxKey), message.Target, message.Kind, message.Payload, message.Sender, Due: message.Due)
            { JobGeneration = generation }).WithInboxScope(Scope).AsEngineTicket();

    /// <summary>The ticket, deadline or result in <paramref name="row"/>.</summary>
    internal static Message Decode(MessageEntity row)
    {
        if (row.Kind == Kinds.Job) return DecodeTicket(row);
        if (row.Payload is null || row.EventMatch is not null || row.Start is not null || row.Sender != row.Target ||
            row.KeepUntil is not null || row.ReplyTo is not null || row.JobGeneration is < 0 or long.MaxValue) throw new RootShapeRefusal();
        var message = row.Kind switch
        {
            Kinds.JobDeadline when row.Due > 0 && Json.Read<JobDeadline>(row.Payload) is { Key.Length: > 0 } timer =>
                RootJobTicket.Deadline(row.Target, timer.Key, row.JobGeneration, row.Due),
            Kinds.JobFinished when row.Due == 0 && Json.Read<JobFinished>(row.Payload) is { Key.Length: > 0 } outcome =>
                RootJobTicket.RecordedResult(row.Target, outcome.Key, row.JobGeneration, row.Payload),
            _ => throw new RootShapeRefusal()
        };
        return row.Id == RowId(message.InboxKey) && row.Payload == message.Payload ? message : throw new RootShapeRefusal();
    }

    private static Message DecodeTicket(MessageEntity row)
    {
        if (row.Kind != Kinds.Job || row.Payload is null || row.EventMatch is not null || row.Start is not null ||
            row.Sender != row.Target || row.Due != 0 || row.KeepUntil is not null || row.ReplyTo is not null ||
            row.JobGeneration is < 0 or long.MaxValue || Json.Read<JobTicket>(row.Payload) is not { Key.Length: > 0 } ticket)
            throw new RootShapeRefusal();
        var key = InboxKey.Ticket(row.Target, ticket.Key, 1, row.JobGeneration);
        var message = (new Message(key.Id, new InstanceRef(row.Target), row.Kind, row.Payload, row.Sender,
            TargetCreation: 1, SenderCreation: 1) { JobGeneration = row.JobGeneration }).WithInboxScope(key.Scope);
        return row.Id == RowId(key) && RootJobTicket.Read(message, row.Target, ticket.Model) is not null ? message : throw new RootShapeRefusal();
    }
}
