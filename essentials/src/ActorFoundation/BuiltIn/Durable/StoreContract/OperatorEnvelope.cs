using System.Text.Json;
using System.Text.Json.Serialization;
using Kernel.Durable;
using Kinds = Kernel.Durable.Kinds;

namespace Kernel.Foundation.Hosting;

/// <summary>
/// How an operator command is written into its inbox row. Every store writes the same text. The row's id is its occurrence: the
/// workflow, a digest of the operation and a part that is never used again.
/// </summary>
internal static class OperatorEnvelope
{
    internal const string Prefix = "!kernel-operator/1:";
    internal const string HeldPrefix = "!kernel-held-operator/1:";
    internal const string TerminateThenDeletePrefix = "!kernel-operator/2:";
    internal const string RetentionDeletePrefix = "!kernel-operator/3:";
    internal const string OccurrencePrefix = "operator/";
    internal const string RetentionOperationPrefix = "~retention-";

    internal sealed record Stored(string Reference, string Operation, long Creation, string Kind, [property: JsonRequired] bool ExplicitZeroDue)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public FoundationTerminalStamp? Terminal { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public FoundationParkMark? Park { get; init; }

        // A Recover, and a Terminate or Delete of a parked workflow, carry the ordinary admission window. They give it to each kept
        // row that they restore or clear.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? Window { get; init; }

        // The store's own control that clears the next page of an open clearing.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? Clear { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? FailedDeliveryProof { get; init; }
    }

    /// <summary>A command as its row holds it.</summary>
    internal sealed record Command(Stored Header, bool ThenDelete, bool ByRetention, bool Held);

    internal static bool IsStored(string? header) => header is not null &&
        (header.StartsWith(Prefix, StringComparison.Ordinal) || header.StartsWith(TerminateThenDeletePrefix, StringComparison.Ordinal) ||
         header.StartsWith(RetentionDeletePrefix, StringComparison.Ordinal) || header.StartsWith(HeldPrefix, StringComparison.Ordinal));

    internal static bool IsOccurrence(InboxKey key) => key.Scope == InboxKey.FoundationOccurrenceScope && key.Match is null &&
        key.Id.StartsWith(OccurrencePrefix, StringComparison.Ordinal);

    internal static bool IsReply(string address, long? expectedDeadline = null) =>
        ReplyTo.Parse(address) is { Node.Length: > 0, Request.Length: > 0, Deadline: > 0, BeforeCommit: false } route &&
        (expectedDeadline is null || route.Deadline == expectedDeadline);

    /// <summary>The digest that names an operation in its receipt. A retried delivery also names the Park it resolves.</summary>
    internal static string Digest(string operation, FoundationParkMark? retryPark = null) =>
        FoundationRootCreator.OperationDigest(retryPark is null ? operation :
            DurableKeyJson.Write(new { Operation = operation, Retry = retryPark }));

    /// <summary>The operation id of a cleanup by the retention worker. The same workflow, end and policy give the same id.</summary>
    internal static string RetentionOperation(string tenant, string reference, long creation, FoundationTerminalStamp terminal,
        long policyRevision) =>
        RetentionOperationPrefix + FoundationRootCreator.OperationDigest(
            DurableKeyJson.Write(new { tenant, reference, Creation = creation, Mark = terminal, PolicyRevision = policyRevision }));

    internal static (string Id, string Header) Encode(OperatorCommandRequest command, string operation, string digest, long creation,
        FoundationTerminalStamp? terminal, FoundationParkMark? park, long? window, string? failedDelivery)
    {
        var prefix = command.ByRetention ? RetentionDeletePrefix : command.ThenDelete ? TerminateThenDeletePrefix : Prefix;
        var header = (command.Reply is null ? "" : HeldPrefix) + prefix +
            DurableKeyJson.Write(new Stored(command.Reference, operation, creation, command.Kind, command.Due == 0)
            {
                Terminal = terminal, Park = park, Window = window, FailedDeliveryProof = failedDelivery
            });
        return (Occurrence(command.Reference, digest), header);
    }

    /// <summary>
    /// The next control of an open clearing: the kind, operation and Park mark of the Terminate or Delete under a new occurrence.
    /// </summary>
    internal static (string Id, string Header) ClearControl(string reference, string operation, string kind, FoundationParkMark park,
        long window, bool thenDelete) =>
        (Occurrence(reference, Digest(operation)), (thenDelete ? TerminateThenDeletePrefix : Prefix) +
            DurableKeyJson.Write(new Stored(reference, operation, 1, kind, false) { Park = park, Window = window, Clear = true }));

    private static string Occurrence(string reference, string digest) => $"{OccurrencePrefix}{reference}/{digest}/{Guid.NewGuid():N}";

    /// <summary>Reads a command back, or throws when the row does not hold one that this format could have written.</summary>
    internal static Command Read(string? text, string reference, string occurrence, string kind, long due, bool hasReply)
    {
        if (!IsStored(text) || kind is not (Kinds.Suspend or Kinds.Resume or Kinds.Terminate or Kinds.Delete or Kinds.Recover))
            throw Unexpected("Unexpected stored one-way operator envelope.");
        var held = text!.StartsWith(HeldPrefix, StringComparison.Ordinal);
        if (held != hasReply || held && kind is not (Kinds.Terminate or Kinds.Delete))
            throw Unexpected("Unexpected stored operator reply route.");

        var wire = held ? text[HeldPrefix.Length..] : text;
        var thenDelete = wire.StartsWith(TerminateThenDeletePrefix, StringComparison.Ordinal);
        var byRetention = wire.StartsWith(RetentionDeletePrefix, StringComparison.Ordinal);
        var prefix = byRetention ? RetentionDeletePrefix : thenDelete ? TerminateThenDeletePrefix : Prefix;
        if (!wire.StartsWith(prefix, StringComparison.Ordinal)) throw Unexpected("Unexpected stored operator framing.");
        Stored? header;
        try { header = DurableKeyJson.Read<Stored>(wire[prefix.Length..]); }
        catch (JsonException error) { throw Unexpected("Invalid stored operator framing.", error); }
        if (header is null) throw Unexpected("Invalid stored operator framing.");

        var command = new Command(header, thenDelete, byRetention, held);
        if (header.Reference != reference || header.Kind != kind || header.Creation != 1 || header.Operation is not { Length: > 0 } ||
            header.ExplicitZeroDue && due != 0 || !IsConsistent(command, due) ||
            !occurrence.StartsWith(OccurrencePrefix, StringComparison.Ordinal) ||
            !RootAdmissionWire.MatchesOccurrence(reference, header.Operation, occurrence[OccurrencePrefix.Length..], retentionDelete: byRetention,
                admittedDigest: header.FailedDeliveryProof is null ? null : Digest(header.Operation, header.Park)))
            throw Unexpected("The operator occurrence differs from its bound reference and operation.");
        return command;
    }

    private static bool IsConsistent(Command command, long due)
    {
        var (header, thenDelete, byRetention, held) = command;
        if (thenDelete && header.Kind != Kinds.Terminate || byRetention && (header.Kind != Kinds.Delete || held) ||
            header.FailedDeliveryProof is { } proof && (header.Kind != Kinds.Recover || !FoundationRootCreator.IsGeneratedReference(proof)))
            return false;
        // Only a Delete of an ended workflow names an end.
        if (header.Kind == Kinds.Delete && header.Park is null ? header.Terminal is not { Revision: > 0 } : header.Terminal is not null)
            return false;
        if (header.Park is not { } park) return header.Kind != Kinds.Recover && header.Window is null && header.Clear is null;
        if (park is not { Revision: > 0, At: > 0 } || header.Window is not >= 0) return false;
        return header.Kind switch
        {
            Kinds.Recover => due == 0 && !header.ExplicitZeroDue && header.Clear is null,
            Kinds.Terminate or Kinds.Delete => !byRetention && (header.Clear is null || header.Clear == true && !held && !header.ExplicitZeroDue),
            _ => false
        };
    }

    private static StoreException Unexpected(string message, Exception? inner = null) => new(Failure.Definite, message, inner);
}
