using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;
using Durable = Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Persistence.InMemory.Testing;

internal sealed class OperatorIngress(Elsa.Workflows.Engine.Durable.InMemoryStore store, Func<BoundScope, string, bool>? authorize)
{
    private static readonly JsonSerializerOptions RecoverJson = new() { Converters = { new RetryHandlesConverter() } };

    public ValueTask<Admission> SendAsync(BoundScope scope, Target target, string id, string kind, string? payload,
        AddOptions? options, CancellationToken cancellationToken, string? replyTo)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        var refused = new Admission(AdmissionOutcome.Refused);
        if (authorize?.Invoke(scope, kind) != true || !Elsa.Workflows.Engine.Durable.InMemoryStore.IsOutsideMessageId(id))
            return new(refused);

        // A migration dispatcher may skip an unavailable exact life. Admission bounds must refuse separately.
        if (kind == Kinds.Migrate && (!Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsName(id) ||
            !Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsContent(payload)))
            return new(refused);

        string? selection = null;
        string? deleteTarget = null;
        Elsa.Workflows.Engine.Durable.ParkRecoveryMode? recoverMode = null;
        IReadOnlyList<string>? recoverHandles = null;
        if (kind is Kinds.Terminate or Kinds.Delete or Kinds.Discard or Kinds.Recover)
        {
            OperatorCommand? command;
            if (!Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsContent(payload)) return new(refused);
            try { command = payload is null ? null : JsonSerializer.Deserialize<OperatorCommand>(payload, kind == Kinds.Recover ? RecoverJson : null); }
            catch (JsonException) { return new(refused); }
            if (command?.ThenDelete == true)
            {
                if (kind != Kinds.Terminate || authorize.Invoke(scope, Kinds.Delete) != true ||
                    command.ExpectedTarget is not { Id.Length: > 0 } expected)
                    return new(refused);
                deleteTarget = expected.Id;
            }
            if (command is not { Selection.Length: > 0 } &&
                (kind != Kinds.Terminate || command?.Selection is not null))
                return new(new Admission(AdmissionOutcome.Refused, Reason: RefusalReason.StaleSelection));
            if (kind == Kinds.Recover)
            {
                recoverMode = command switch
                {
                    { Mode: RecoverMode.Resume, Handles: null or { Count: 0 } } => Elsa.Workflows.Engine.Durable.ParkRecoveryMode.Resume,
                    { Mode: RecoverMode.RetryAll, Handles: null or { Count: 0 } } => Elsa.Workflows.Engine.Durable.ParkRecoveryMode.RetryAll,
                    { Mode: RecoverMode.Retry } when Elsa.Workflows.Engine.Durable.InMemoryStore.FitsFoundationRetryHandles(command.Handles) => Elsa.Workflows.Engine.Durable.ParkRecoveryMode.Retry,
                    _ => null
                };
                if (recoverMode is null) return new(refused);
                if (recoverMode == Elsa.Workflows.Engine.Durable.ParkRecoveryMode.Retry) recoverHandles = command?.Handles;
            }
            selection = command?.Selection;
        }

        var receipt = store.AdmitFoundationOperator(scope.Tenant, (target as Target.Ref)?.Actor.Id,
            (target as Target.Key)?.CallerKey, id, kind, payload, options?.DueAt, options?.KeepFor, selection, replyTo, recoverMode, recoverHandles, deleteTarget);
        return new(AdmissionFor(receipt, missingIsTargetMismatch: kind == Kinds.Migrate && target is Target.Ref));
    }

    internal static Admission AdmissionFor((Elsa.Workflows.Engine.Durable.InMemoryStore.OperatorAdmission Outcome, string? Reference) receipt,
        bool missingIsTargetMismatch) => receipt.Outcome switch
    {
        Elsa.Workflows.Engine.Durable.InMemoryStore.OperatorAdmission.Accepted => new Admission(AdmissionOutcome.Accepted, new ActorRef(receipt.Reference!)),
        Elsa.Workflows.Engine.Durable.InMemoryStore.OperatorAdmission.Duplicate => new Admission(AdmissionOutcome.Duplicate, new ActorRef(receipt.Reference!)),
        Elsa.Workflows.Engine.Durable.InMemoryStore.OperatorAdmission.StaleSelection => new Admission(AdmissionOutcome.Refused, Reason: RefusalReason.StaleSelection),
        Elsa.Workflows.Engine.Durable.InMemoryStore.OperatorAdmission.Unavailable when missingIsTargetMismatch =>
            new Admission(AdmissionOutcome.Refused, Reason: RefusalReason.TargetMismatch),
        Elsa.Workflows.Engine.Durable.InMemoryStore.OperatorAdmission.TargetMismatch => new Admission(AdmissionOutcome.Refused, Reason: RefusalReason.TargetMismatch),
        _ => new Admission(AdmissionOutcome.Refused)
    };

    // Bound the list while reading the operator payload, before it reaches the store.
    private sealed class RetryHandlesConverter : JsonConverter<IReadOnlyList<string>>
    {
        public override IReadOnlyList<string> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException();
            var handles = new List<string>();
            var bytes = 0;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray) return handles.AsReadOnly();
                if (reader.TokenType != JsonTokenType.String || handles.Count == Elsa.Workflows.Engine.Durable.InMemoryStore.MaxRetryHandles ||
                    (reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length) > 6 * Elsa.Workflows.Engine.Durable.InMemoryStore.MaxRetryTokenChars)
                    throw new JsonException();
                var handle = reader.GetString()!;
                bytes += Encoding.UTF8.GetByteCount(handle);
                if (handle.Length is 0 or > Elsa.Workflows.Engine.Durable.InMemoryStore.MaxRetryTokenChars || bytes > Elsa.Workflows.Engine.Durable.InMemoryStore.MaxRetryHandleBytes)
                    throw new JsonException();
                handles.Add(handle);
            }
            throw new JsonException();
        }

        public override void Write(Utf8JsonWriter writer, IReadOnlyList<string> value, JsonSerializerOptions options) =>
            throw new NotSupportedException();
    }
}
