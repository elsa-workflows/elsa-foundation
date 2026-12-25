using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.Foundation.Hosting.RootAdmissionWire;
using static Kernel.EntityFramework.PostgresRootAdmissionStatements;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    internal static bool IsStoredDirect(string? value) => value?.StartsWith(DirectPrefix, StringComparison.Ordinal) == true ||
        IsHeldDirect(value) || IsAuthoredEvent(value) || IsPublicEvent(value) || value?.StartsWith(KeyedDirectPrefix, StringComparison.Ordinal) == true;

    private static bool IsAuthoredEvent(string? value) => value?.StartsWith(AuthoredEventDirectPrefix, StringComparison.Ordinal) == true;
    private static bool IsHeldPublicEvent(string? value) => value?.StartsWith(HeldPublicEventDirectPrefix, StringComparison.Ordinal) == true;
    private static bool IsPublicEvent(string? value) => value?.StartsWith(PublicEventDirectPrefix, StringComparison.Ordinal) == true ||
        IsHeldPublicEvent(value);
    private static bool IsHeldKeyedDirect(string? value) => value?.StartsWith(HeldKeyedDirectPrefix, StringComparison.Ordinal) == true;
    internal static bool IsHeldDirect(string? value) => value?.StartsWith(HeldDirectPrefix, StringComparison.Ordinal) == true ||
        IsHeldPublicEvent(value) || IsHeldKeyedDirect(value);

    internal enum DirectResult { Accepted, Duplicate, Refused, MissingTarget, Expired }

    internal async Task<HeldRootAdmission> PublishRequestAsync(HeldRootRequest request, string key, string? payload, CancellationToken token)
    {
        if (!RootEventAdmission.IsValidPublicRequest(request, key, payload)) return HeldRootAdmission.Refused;
        for (var retry = 0; ; retry++)
        {
            try { return await PublishRequestOnceAsync(request, key, payload, deduplicationWindow, token); }
            catch (RootEventAdmission.HeldPublicEventExpired) { return HeldRootAdmission.Expired; }
            catch (PostgresException error) when (retry < 2 &&
                error.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure)
            {
                // The database rolled back the whole attempt. Keep the caller's original deadline and operation id.
                await Task.Delay(TimeSpan.FromMilliseconds(10 * (retry + 1)), token);
            }
        }
    }

    private async Task<HeldRootAdmission> PublishRequestOnceAsync(HeldRootRequest request, string key, string? payload,
        TimeSpan window, CancellationToken token)
    {
        using var attempt = pressure?.Begin(request.Tenant, RootAdmissionKind.Input);
        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
        await RootAdmissionStatements.For(db).LockKeysAsync(db, [request.Tenant + "_" + key], token);
        var now = await RootAdmissionStatements.For(db).ReadClockAsync(db, token);
        var result = await RootEventAdmission.PublishHeldPublicAsync(db, request, key, payload, now, window, attempt, token);
        await CommitAsync(db, transaction, token);
        if (result == HeldRootAdmission.Accepted) attempt?.Committed();
        return result;
    }

    /// <returns>True for a new send, false for a duplicate and null for an unavailable exact life or invalid input.</returns>
    internal async Task<bool?> AdmitDirectAsync(string tenant, string reference, string id, string kind, string? payload = null,
        long? due = null, TimeSpan? keepFor = null, CancellationToken cancellationToken = default)
        => await AdmitDirectResultAsync(tenant, reference, id, kind, payload, due, keepFor, cancellationToken) switch
        {
            DirectResult.Accepted => true,
            DirectResult.Duplicate => false,
            _ => null
        };

    internal async Task<DirectResult> AdmitDirectResultAsync(string tenant, string reference, string id, string kind, string? payload = null,
        long? due = null, TimeSpan? keepFor = null, CancellationToken cancellationToken = default)
        => await AdmitDirectCoreAsync(tenant, reference, id, kind, payload, due, keepFor, null, cancellationToken);

    internal Task<DirectResult> AdmitDirectRequestAsync(string tenant, string reference, string kind, string? payload,
        string node, Request request, bool early, CancellationToken cancellationToken, TimeSpan? keepFor = null, long? dueAt = null)
    {
        if (request.Tenant != tenant || request.Done || !IsValidReplyNode(node))
            return Task.FromResult(DirectResult.Refused);
        return AdmitDirectCoreAsync(tenant, reference, request.Id, kind, payload, dueAt, keepFor,
            new(request.ReplyAddress(node, early), request.Deadline), cancellationToken);
    }

    internal async ValueTask<long> ReadReplyTimeAsync(CancellationToken cancellationToken)
    {
        await using var db = create();
        return await RootAdmissionStatements.For(db).ReadClockAsync(db, cancellationToken);
    }

    private sealed record DirectReply(string Address, long Deadline);

    private static bool IsValidReplyNode(string node) => !string.IsNullOrWhiteSpace(node) && node.Length <= 256 &&
        !node.Contains('|') && !node.Contains('\0') && !DurableKeyJson.HasUnpairedSurrogate(node);

    private async Task<DirectResult> AdmitDirectCoreAsync(string tenant, string reference, string id, string kind, string? payload,
        long? due, TimeSpan? keepFor, DirectReply? reply, CancellationToken cancellationToken)
    {
        if (!FoundationRootCreator.IsGeneratedReference(reference) || !FoundationMetadataLimits.IsOutsideMessageId(id) || !FoundationMetadataLimits.IsOrdinaryKind(kind) ||
            !FoundationMetadataLimits.FitsContent(payload)) return DirectResult.Refused;
        var window = ReceiptWindow(deduplicationWindow, keepFor);
        var windowMs = (long)window.TotalMilliseconds;
        var digest = FoundationRootCreator.OperationDigest(id);
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Input);
        await using var db = create();
        var statements = RootAdmissionStatements.For(db);
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        await statements.LockFormatAsync(db, cancellationToken);
        var address = await statements.ReadRootAddressAsync(db, tenant, reference, cancellationToken);
        if (address is null) return await RefuseAsync(DirectResult.MissingTarget);
        if (attempt?.IsBusy == true)
        {
            if (await HasReceiptAsync()) return await DuplicateAsync();
            attempt.RequireCapacity();
        }
        var status = await AdmissionStatusAsync(db, address, tenant, reference, cancellationToken, requireCheckpoint: reply is not null);
        if (status is null)
        {
            if (await HasReceiptAsync()) return await DuplicateAsync();
            return await RefuseAsync(DirectResult.MissingTarget);
        }
        if (!await AcceptsDirectInputAsync(db, address, tenant, reference, status, reply is not null, cancellationToken))
        {
            // A Faulted or Cancelled checkpoint ends only in a family that ends that status, under the family's prefix.
            var terminal = status == InstanceStatus.Finished ||
                status == InstanceStatus.Faulted ||
                status is (InstanceStatus.Faulted or InstanceStatus.Cancelled) &&
                await statements.IsQualifiedTerminalAsync(db, address, tenant, reference, status.Value,
                    RootState.Prefix, cancellationToken);
            if (terminal && await HasReceiptAsync()) return await DuplicateAsync();
            return await RefuseAsync(DirectResult.Refused);
        }

        if (reply is not null && !await statements.IsBeforeDeadlineAsync(db, reply.Deadline, cancellationToken))
            return await RefuseAsync(DirectResult.Expired);

        var target = new InstanceRef(address.Id);
        try { attempt?.Require(target.Partition); }
        catch (RootAdmissionRefused)
        {
            if (await HasReceiptAsync()) return await DuplicateAsync();
            throw;
        }
        var until = await statements.ClaimDirectReceiptAsync(db, reference, digest, windowMs, cancellationToken);
        if (until is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return DirectResult.Duplicate;
        }

        var occurrence = $"{reference}/{digest}/{Guid.NewGuid():N}";
        var (header, body, storedKind) = EncodeDirect(id, address.Creation, kind, payload, due, held: reply is not null);
        if (!FitsEnvelope(header, body, reply?.Address))
            return await RefuseAsync(DirectResult.Refused);

        db.Messages.Add(new MessageEntity
        {
            Id = occurrence, InboxScope = InboxKey.FoundationOccurrenceScope, Target = target.Id, Partition = target.Partition,
            Kind = storedKind, Payload = body, Start = header, Due = due ?? 0,
            KeepUntil = until.Value, ReplyTo = reply?.Address
        });
        await db.SaveChangesAsync(cancellationToken);
        db.InboxWrites.Add(target.Partition);
        await CommitAsync(db, transaction, cancellationToken);
        attempt?.Committed();
        return DirectResult.Accepted;

        Task<bool> HasReceiptAsync() => statements.HasDirectReceiptAsync(db, reference, digest, cancellationToken);

        async Task<DirectResult> DuplicateAsync()
        {
            await transaction.CommitAsync(cancellationToken);
            return DirectResult.Duplicate;
        }

        async Task<DirectResult> RefuseAsync(DirectResult reason)
        {
            await transaction.RollbackAsync(cancellationToken);
            return reason;
        }
    }

    private static async Task<bool> AcceptsDirectInputAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        InstanceStatus? status, bool held, CancellationToken token) =>
        status == InstanceStatus.Running ||
        status == InstanceStatus.Faulted && !held &&
        await RootAdmissionStatements.For(db).IsParkedAsync(db, address, tenant, reference, token);

    private static Task<CreationAddress?> RootAddressAsync(KernelDb db, string tenant, string reference, CancellationToken cancellationToken) =>
        RootAdmissionStatements.For(db).ReadRootAddressAsync(db, tenant, reference, cancellationToken);

    // A pending creator admits its first inputs. Re-read the checkpoint when the first commit wins the lock.
    private static async Task<InstanceStatus?> AdmissionStatusAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        CancellationToken cancellationToken, bool requireCheckpoint = false)
    {
        var statements = RootAdmissionStatements.For(db);
        var status = await statements.LockRootStatusAsync(db, address, tenant, reference, cancellationToken);
        if (status is not null || requireCheckpoint) return status;
        return await statements.LockPendingCreatorAsync(db, reference, cancellationToken)
            ? InstanceStatus.Running
            : await statements.LockRootStatusAsync(db, address, tenant, reference, cancellationToken);
    }

    internal async Task<IReadOnlyList<Message>> ReadPendingDirectAsync(string tenant, string reference,
        CancellationToken cancellationToken = default)
    {
        if (!FoundationRootCreator.IsGeneratedReference(reference)) return [];
        await using var db = create();
        await EfStore.RequireStoreVersionsAsync(db, cancellationToken);
        var rows = await RootAdmissionStatements.For(db).ReadPendingDirectAsync(db, tenant, reference, cancellationToken);
        return rows.Select(row => DecodeDirect(row, reference, true, true, true,
            true, true, true)).ToArray();
    }

    internal static bool MatchesDirectOccurrence(string reference, string operation, string occurrence, bool retentionDelete = false,
        bool keyed = false, string? admittedDigest = null)
    {
        if (!FoundationRootCreator.IsGeneratedReference(reference) || operation is null) return false;
        if (retentionDelete
            ? !operation.StartsWith(RetentionOperationPrefix, StringComparison.Ordinal) ||
                !FoundationRootCreator.IsGeneratedReference(operation[RetentionOperationPrefix.Length..])
            : keyed ? !operation.StartsWith("key/", StringComparison.Ordinal) || !FoundationRootCreator.IsGeneratedReference(operation[4..])
                : !FoundationMetadataLimits.IsOutsideMessageId(operation))
            return false;
        var prefix = $"{reference}/{admittedDigest ?? FoundationRootCreator.OperationDigest(operation)}/";
        if (occurrence.Length != prefix.Length + 32 || !occurrence.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var suffix = occurrence.AsSpan(prefix.Length);
        // Admission emits a lowercase, unhyphenated version-4 GUID.
        return suffix[12] == '4' && "89ab".Contains(suffix[16]) && suffix.IndexOfAnyExcept("0123456789abcdef") < 0;
    }

    internal static Message DecodeDirect(MessageEntity row, string reference, bool replies = false, bool liveEventWaits = false,
        bool scheduleControls = false, bool authoredEvents = false, bool publicEvents = false, bool keyedStarts = false)
    {
        var held = IsHeldDirect(row.Start);
        var authoredEvent = IsAuthoredEvent(row.Start);
        var publicEvent = IsPublicEvent(row.Start);
        if (authoredEvent && !authoredEvents)
            throw new StoreException(Failure.Definite, "Unsupported authored root event delivery.");
        if (publicEvent && !publicEvents)
            throw new StoreException(Failure.Definite, "Unsupported public root event delivery.");
        if (held != (row.ReplyTo is not null) || held &&
            (!replies || ReplyTo.Parse(row.ReplyTo!) is not { Node.Length: > 0, Request.Length: > 0, Deadline: > 0 }))
            throw new StoreException(Failure.Definite, "Unsupported PostgreSQL public reply route.");
        if (row.JobGeneration != 0)
            throw new StoreException(Failure.Definite, "Unsupported PostgreSQL public input envelope.");
        var header = ReadDirectHeader(row.Start, reference, row.Id, authoredEvent, publicEvent, keyedStarts);
        if (IsHeldKeyedDirect(row.Start) && (row.Due != 0 || header.ExplicitZeroDue || row.Sender is not null))
            throw new StoreException(Failure.Definite, "Unsupported held keyed input envelope.");
        var payload = header.EscapedPayload ? DurableKeyJson.Read<string>(row.Payload!) : row.Payload;
        var kind = header.EscapedKind ?? row.Kind;
        if (header.ScheduleControl is { } control)
        {
            if (!scheduleControls || held || header.EventWait is not null || header.ExplicitZeroDue ||
                row is not { Due: 0, KeepUntil: not null, Sender: null, InboxScope: InboxKey.FoundationOccurrenceScope, EventMatch: null })
                throw new StoreException(Failure.Definite, "Unsupported trusted schedule control envelope.");
            ScheduleControlIntent.RequireStored(control, header.Operation, kind, payload);
        }
        EventMatch? match = null;
        if (kind == Kinds.Event || header.EventWait is not null || authoredEvent || publicEvent)
        {
            var separator = header.EventWait?.Key?.IndexOf('_') ?? -1;
            if (!liveEventWaits || !held && !authoredEvent && !publicEvent || kind != Kinds.Event || row.Sender is not null || row.Due != 0 ||
                header.ExplicitZeroDue || row.KeepUntil is null || header.EventWait is not { Key: { } key, Wait: { } wait } ||
                header.ScheduleControl is not null || row.InboxScope != InboxKey.FoundationOccurrenceScope || row.EventMatch is not null ||
                separator is not (> 0 and <= 64) ||
                !FoundationMetadataLimits.FitsLiveWaitName(key[(separator + 1)..]) || !FoundationMetadataLimits.FitsLiveWaitName(wait))
                throw new StoreException(Failure.Definite, "Invalid root event delivery.");
            match = new(key, header.Operation, row.Target, wait, header.Creation);
        }
        return new Message(header.Operation, new(row.Target), kind, payload,
            Due: row.Due != 0 || header.ExplicitZeroDue ? row.Due : null, KeepUntil: row.KeepUntil, ReplyTo: row.ReplyTo, TargetCreation: header.Creation)
            {
                StorageId = row.Id, ProjectedEvent = match,
                FoundationScheduleControl = header.ScheduleControl is { } trusted ? (trusted.Tenant, trusted.ActorType) : null
            }.WithInboxScope(row.InboxScope);
    }

    private static StoredDirect ReadDirectHeader(string? wire, string reference, string occurrence, bool authoredEvent, bool publicEvent,
        bool keyedStarts)
    {
        if (!IsStoredDirect(wire))
            throw new StoreException(Failure.Definite, "Unsupported PostgreSQL public input envelope.");
        var heldKeyed = IsHeldKeyedDirect(wire);
        var keyed = heldKeyed || wire!.StartsWith(KeyedDirectPrefix, StringComparison.Ordinal);
        if (keyed && !keyedStarts)
            throw new StoreException(Failure.Definite, "Unsupported keyed root delivery.");
        var prefix = publicEvent ? IsHeldPublicEvent(wire) ? HeldPublicEventDirectPrefix : PublicEventDirectPrefix :
            authoredEvent ? AuthoredEventDirectPrefix : heldKeyed ? HeldKeyedDirectPrefix :
            keyed ? KeyedDirectPrefix : IsHeldDirect(wire) ? HeldDirectPrefix : DirectPrefix;
        var header = DurableKeyJson.Read<StoredDirect>(wire![prefix.Length..]);
        if (header is not { Creation: 1 })
            throw new StoreException(Failure.Definite, "Public input occurrence differs from its admitted identity.");
        var matchesOccurrence = publicEvent
            ? FoundationRootCreator.IsGeneratedReference(header.EventOccurrence) && header.EventWait?.Wait is { } publicWait &&
                header.Operation is { } eventId && occurrence == PublicEventOccurrence(reference, header.EventOccurrence!, eventId, publicWait)
            : header.EventOccurrence is null && (authoredEvent
                ? header.Operation is { } id && FoundationSelfSend.IsHandle(id) &&
                    header.EventWait?.Wait is { } wait && occurrence == AuthoredEventOccurrence(reference, id, wait)
                : MatchesDirectOccurrence(reference, header.Operation, occurrence, keyed: keyed));
        if (!matchesOccurrence || keyed && (header.EventWait is not null || header.ScheduleControl is not null))
            throw new StoreException(Failure.Definite, "Public input occurrence differs from its admitted identity.");
        return header;
    }

    internal static (string Id, string Kind, long? Due) InspectDirectHeader(string? wire, string reference,
        string occurrence, string kind, long due, bool hasReply)
    {
        var held = IsHeldDirect(wire);
        if (held != hasReply)
            throw new StoreException(Failure.Definite, "Unsupported PostgreSQL public reply route.");
        var authoredEvent = IsAuthoredEvent(wire);
        var publicEvent = IsPublicEvent(wire);
        var header = ReadDirectHeader(wire, reference, occurrence, authoredEvent, publicEvent, true);
        if (IsHeldKeyedDirect(wire) && (due != 0 || header.ExplicitZeroDue))
            throw new StoreException(Failure.Definite, "Unsupported held keyed input envelope.");
        return (header.Operation, header.EscapedKind ?? kind, due != 0 || header.ExplicitZeroDue ? due : null);
    }

    internal static StoredDirect InspectReplayableDirectHeader(string wire, string reference,
        string occurrence, string kind, long due)
    {
        InspectDirectHeader(wire, reference, occurrence, kind, due, hasReply: false);
        var authored = IsAuthoredEvent(wire);
        var published = IsPublicEvent(wire);
        return ReadDirectHeader(wire, reference, occurrence, authored, published, true);
    }
}
