using System.Security.Cryptography;
using System.Text;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootAdmissionWire;
using static Kernel.EntityFramework.PostgresRootAdmissionStatements;

namespace Kernel.EntityFramework;

/// <summary>Store operations for externally generated root starts in the single-host PostgreSQL preview.
/// The calling host supplies the tenant from its bound ingress scope. Schema installation is explicit.</summary>
internal sealed partial class PostgresRootAdmission(Func<KernelDb> create, TimeSpan deduplicationWindow, bool lockOrdinaryWrites = false,
    RootAdmissionPressure? pressure = null, string? scheduleActorType = null)
{
    internal RootAdmissionPressure? Pressure => pressure;

    internal bool UsesDatabaseFactory(Func<KernelDb> factory) => create == factory;

    internal sealed record Receipt(string Reference, bool Duplicate)
    {
        // The actor whose creator message this admission committed. Its owner has not heard of that row.
        internal InstanceRef? EnqueuedActor { get; init; }
    }
    internal sealed record PinnedRootSource(uint Marker, uint Namespace, RootIssuer? Issuer, long? PreparedTable = null) : RootSource(Issuer)
    {
        internal override bool SameStore(RootSource other) =>
            other is PinnedRootSource pin && pin.Marker == Marker && pin.Namespace == Namespace;
    }
    // Bound the formatting and payload cost of a duplicate that loses the batched receipt claim.
    private const int BatchedStartInputCodeUnits = 8 * 1024;

    internal static bool IsIssuedReferenceShape(string? reference) =>
        FoundationRootCreator.IsGeneratedReference(reference);

    internal static void RequireActorType(string actorType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorType);
        if (!FoundationMetadataLimits.FitsName(actorType))
            throw new ArgumentException("Invalid PostgreSQL root actor type.", nameof(actorType));
    }

    internal async Task<FoundationReadCursor> OpenJournalCursorAsync(CancellationToken cancellationToken)
    {
        await using var db = create();
        return await OpenJournalCursorAsync(db, cancellationToken);
    }

    internal static Task<FoundationReadCursor> OpenJournalCursorAsync(KernelDb db, CancellationToken cancellationToken) =>
        OpenCursorAsync(db, readSource: true, cancellationToken);

    // Ingress opens on the strict admission source. Only reads may open while the source is renamed.
    internal static Task RequireIngressIssuerAsync(KernelDb db, CancellationToken cancellationToken) =>
        OpenCursorAsync(db, readSource: false, cancellationToken);

    private static async Task<FoundationReadCursor> OpenCursorAsync(KernelDb db, bool readSource, CancellationToken cancellationToken)
    {
        await EfStore.RequireStoreVersionsAsync(db, cancellationToken);
        try
        {
            return await ReadCursorAsync(db, readSource, cancellationToken);
        }
        catch (Exception error) when (RootAdmissionStatements.For(db).IsUnavailableSource(error))
        {
            throw new StoreFormatException("The root read issuer schema is unreadable.", error);
        }
    }

    // Operator selections write, so they keep the strict admission source.
    private static Task<FoundationReadCursor> ReadSelectionCursorAsync(KernelDb db, CancellationToken cancellationToken) =>
        ReadCursorAsync(db, readSource: false, cancellationToken);

    private static async Task<FoundationReadCursor> ReadCursorAsync(KernelDb db, bool readSource, CancellationToken cancellationToken) =>
        new(HMACSHA256.HashData(await RootAdmissionStatements.For(db).ReadIssuerKeyAsync(db, readSource, cancellationToken),
            "elsa-preview/journal-cursor/1"u8));

    internal const string RootIssuerMissing = "The root issuer is missing from the checkpoint's store schema.";

    internal static Task<byte[]> ReadRootIssuerKeyAsync(KernelDb db, CancellationToken cancellationToken) =>
        RootAdmissionStatements.For(db).ReadIssuerKeyAsync(db, readSource: false, cancellationToken);

    internal async Task InstallAsync(CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await InstallAsync(db, cancellationToken);
    }

    internal static async Task InstallAsync(KernelDb db, CancellationToken cancellationToken, bool exclusiveFormat = false)
    {
        if (!db.Database.IsNpgsql()) throw new InvalidOperationException("Root admission requires PostgreSQL.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var exclusive = exclusiveFormat || db.UsesRootTerminalSelection;
        await EfStore.LockCompatibleStoreFormatAsync(db, cancellationToken, exclusive);
        await InstallUnderFormatFenceAsync(db, cancellationToken);
        // The install may have changed definitions that running nodes proved. They read the new generation in their
        // next operation.
        if (exclusive) await StoreFormatLock.IncrementGenerationAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task InstallUnderFormatFenceAsync(KernelDb db, CancellationToken cancellationToken,
        bool existingAuthoritiesOnly = false)
    {
        await EfStore.RequirePreviewInstallSchemaAsync(db, cancellationToken);
        // A second Embedded process can open the same preview database while the first is installing.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(48602345, 1)", cancellationToken);
        var createKeyedAuthority = db.UsesRootKeyedStarts && await RootKeyedAdmission.MayCreatePostgresAuthorityAsync(db, cancellationToken);
        var createPublicEventAuthority = db.UsesRootPublicEventStarts &&
            await RootEventStarts.MayCreatePostgresPublicAuthorityAsync(db, cancellationToken);
        var createRetainedResponseAuthority = db.UsesRetainedRootResponse &&
            await EfStore.MayCreatePostgresRetainedResponseAuthorityAsync(db, cancellationToken);
        var createPreparedWaitAuthority = db.UsesPreparedWaitDelivery &&
            await MayCreatePreparedWaitAuthorityAsync(db, cancellationToken);
        if (existingAuthoritiesOnly && (createKeyedAuthority || createPublicEventAuthority || createRetainedResponseAuthority || createPreparedWaitAuthority))
            throw new StoreFormatException("The shipped PostgreSQL root authority is incomplete.");
        const string definitions = """
            CREATE TABLE IF NOT EXISTS "FoundationRootIssuer" (
                "Singleton" boolean PRIMARY KEY CHECK ("Singleton"), "Key" bytea NOT NULL,
                "Partitions" integer NOT NULL CHECK ("Partitions" > 0));
            CREATE TABLE IF NOT EXISTS "FoundationRootBirths" (
                "Reference" text COLLATE "C" PRIMARY KEY, "Tenant" text COLLATE "C" NOT NULL,
                "Actor" text COLLATE "C" NOT NULL, "Partition" integer NOT NULL REFERENCES "Partitions" ("Id"),
                "Creation" bigint NOT NULL, "Creator" text NOT NULL, CHECK (length("Tenant") BETWEEN 1 AND 64 AND "Tenant" !~ '[^a-z0-9-]'),
                "Fingerprint" text NOT NULL, "Executable" text COLLATE "C", UNIQUE ("Actor", "Creation"));
            CREATE INDEX IF NOT EXISTS "IX_FoundationRootBirths_Executable" ON "FoundationRootBirths" ("Tenant", "Executable")
                WHERE "Executable" IS NOT NULL;
            CREATE TABLE IF NOT EXISTS "FoundationRootReceipts" (
                "Tenant" text COLLATE "C" NOT NULL, "Operation" text COLLATE "C" NOT NULL,
                "Reference" text COLLATE "C" NOT NULL REFERENCES "FoundationRootBirths" ("Reference") DEFERRABLE INITIALLY DEFERRED,
                "Until" bigint NOT NULL, PRIMARY KEY ("Tenant", "Operation"));
            CREATE INDEX IF NOT EXISTS "IX_FoundationRootReceipts_Until" ON "FoundationRootReceipts" ("Until");
            CREATE INDEX IF NOT EXISTS "IX_FoundationRootInbox_Pending"
                ON "Messages" ("Partition", "Target" COLLATE "C", "Seq", "Id" COLLATE "C")
                WHERE "InboxScope" = -4 AND "EventMatch" IS NULL AND NOT "Done";
            """;
        await db.Database.ExecuteSqlRawAsync(db.UsesRootInlinePromotion
            ? RootInlineBirthRevision.Columns(definitions, sqlite: false) : definitions, cancellationToken);
        if (db.UsesRootInlinePromotion) await RootInlineBirthRevision.InstallPostgresAsync(db, cancellationToken);
        if (db.UsesRootKeyedStarts) await RootKeyedAdmission.InstallPostgresAsync(db, createKeyedAuthority, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "FoundationRootIssuer" SELECT true, {RandomNumberGenerator.GetBytes(32)}, count(*)::integer FROM "Partitions"
            ON CONFLICT DO NOTHING
            """, cancellationToken);
        await EfStore.InstallFirstRootCheckpointsAsync(db, cancellationToken);
        if (db.UsesRootWorkerAssignments) await EfStore.InstallPostgresWorkerAssignmentsAsync(db, cancellationToken);
        if (db.UsesRootScheduleInventory) await RootScheduleInventory.InstallPostgresAsync(db, cancellationToken);
        if (db.UsesRootScheduleControls) await RootScheduleControls.InstallPostgresAsync(db, cancellationToken);
        if (db.UsesRootScheduleLineage) await RootScheduleLineage.InstallPostgresAsync(db, cancellationToken);
        if (db.UsesRootPreparedStarts) await RootPreparedStarts.InstallPostgresAsync(db, cancellationToken);
        if (db.UsesRetainedRootResponse)
            await EfStore.InstallRetainedRootResponsesAsync(db, createRetainedResponseAuthority, cancellationToken);
        if (db.UsesPreparedWaitDelivery)
            await InstallPreparedWaitAuthorityAsync(db, createPreparedWaitAuthority, cancellationToken);
        if (db.UsesRootEventStarts)
            await RootEventStarts.InstallPostgresAsync(db, createPublicEventAuthority, cancellationToken);
        if (db.UsesRootChildren) await EfStore.InstallRootChildCascadeAsync(db, cancellationToken);
        if (db.UsesRootStableBody)
            await db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE "Instances" ADD COLUMN IF NOT EXISTS "FoundationStateWire" bytea
                """, cancellationToken);
        if (db.UsesRootParkOpening)
            await db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE "Instances" ADD COLUMN IF NOT EXISTS "FoundationParkAt" bigint;
                ALTER TABLE "Messages" ADD COLUMN IF NOT EXISTS "FoundationKeptBy" smallint /*kept-by-check*/
                """.Replace("/*kept-by-check*/", EfStore.KeptByCheck, StringComparison.Ordinal)
                .Replace("/*kept-reasons*/", EfStore.KeptReasons(db), StringComparison.Ordinal), cancellationToken);
        if (db.RecordsRootParkRevision)
            await EfStore.InstallRootParkArrivalReasonAsync(db, cancellationToken);
        if (db.UsesRootParkRecovery)
            await EfStore.InstallRootParkRecoveryAsync(db, cancellationToken);
        else if (db.UsesRootParkedOperators)
            await EfStore.InstallRootParkedOutcomeAsync(db, cancellationToken);
        if (db.UsesFailedDeliveryRecovery)
            await db.Database.ExecuteSqlRawAsync($"""
                CREATE TABLE IF NOT EXISTS "{EfStore.SkippedParkEventTable}" ({EfStore.SkippedParkEventColumns(sqlite: false)})
                """, cancellationToken);
        if (db.UsesRootParkedOperators)
            await EfStore.InstallRootParkClearingAsync(db, cancellationToken);
        if (db.UsesRootValueProtocol)
            await EfStore.InstallRootValuesAsync(db, cancellationToken);
        // The actor list and its one projector follow the profile's capabilities, terminal marks included.
        await EfStore.InstallRootActorListAsync(db, cancellationToken);
        if (db.UsesRootRetentionPolicy)
            await EfStore.InstallRootRetentionPolicyAsync(db, cancellationToken);
        if (db.UsesRootParkInspection)
            await EfStore.InstallRootParkReadModelAsync(db, cancellationToken);
        if (db.UsesRootSelfProtocol)
            await EfStore.InstallRootSelfAsync(db, cancellationToken);
        await InstallDirectReceiptsAsync(db, cancellationToken);
        if (db.UsesRootOperatorProtocol)
            await InstallOperatorReceiptsAsync(db, cancellationToken);
        await EfStore.RequireRootDefinitionsAsync(db, cancellationToken);
        await ReadInstalledPartitionCountAsync(db, cancellationToken);
    }

    internal static async Task VerifyInstalledShippedRootAsync(KernelDb db, CancellationToken token)
    {
        if (await RootKeyedAdmission.MayCreatePostgresAuthorityAsync(db, token) ||
            await RootEventStarts.MayCreatePostgresPublicAuthorityAsync(db, token) ||
            await EfStore.MayCreatePostgresRetainedResponseAuthorityAsync(db, token) ||
            await MayCreatePreparedWaitAuthorityAsync(db, token))
            throw new StoreFormatException("The shipped PostgreSQL root authority is incomplete.");

        if (db.UsesFailedDeliveryRecovery && !await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (
                SELECT 1 FROM pg_catalog.pg_class relation
                JOIN pg_catalog.pg_namespace ns ON ns.oid = relation.relnamespace
                WHERE relation.oid = pg_catalog.to_regclass('"FoundationParkSkippedEvents"')
                    AND relation.relkind = 'r' AND relation.relpersistence = 'p'
                    AND ns.nspname = pg_catalog.current_schema()) AS "Value"
            """).SingleAsync(token))
            throw new StoreFormatException("The shipped PostgreSQL failed-delivery recovery table is missing from the store schema.");

        await RequireIngressIssuerAsync(db, token);
        await ReadInstalledPartitionCountAsync(db, token);
        await RootScheduleInventory.RequirePostgresDefinitionsAsync(db, token);
        await RootScheduleControls.RequirePostgresDefinitionsAsync(db, token);
        await RootScheduleLineage.RequirePostgresDefinitionsAsync(db, token);
        await EfStore.VerifyInstalledRootSelfAsync(db, token);

        var references = new PostgresDefinitionReferences();
        await references.CreateAsync(db, token);
        await RootKeyedAdmission.VerifyPostgresDefinitionsAsync(db, token, references);
        await RootEventStarts.VerifyPostgresDefinitionsAsync(db, token, references);
        await EfStore.VerifyPostgresRetainedRootResponsesAsync(db, token, references);
        await VerifyPreparedWaitDefinitionsAsync(db, token);
        await EfStore.RequireRootDefinitionsAsync(db, token);
    }

    internal static async Task<int> ReadInstalledPartitionCountAsync(KernelDb db, CancellationToken cancellationToken)
    {
        var count = await RootAdmissionStatements.For(db).ReadInstalledPartitionsAsync(db, cancellationToken);
        if (count == 0) throw new StoreFormatException("The root issuer and installed virtual partitions must match the checkpoint schema.");
        return count;
    }

    internal async Task<Receipt> AdmitAsync(string tenant, string operation, StartSpec spec, long? due = null,
        TimeSpan? keepFor = null, CancellationToken cancellationToken = default) =>
        (await AdmitCoreAsync(tenant, operation, spec, due, keepFor, null, cancellationToken))!;

    /// <summary>
    /// A root start that holds its caller, on a profile with held replies (<see cref="RootCapabilities.ReplyProtocol"/>): the
    /// creator carries the request's reply route, and the owner answers the caller on the start as it answers one on a direct
    /// input. A repeat of the operation returns the root that operation started, as a start does, and attaches this caller
    /// to nothing. Null when the request's deadline has passed by database time: nothing is admitted.
    /// </summary>
    internal Task<Receipt?> AdmitRootRequestAsync(string tenant, string operation, StartSpec spec, string node, Request request,
        bool early, CancellationToken cancellationToken, TimeSpan? keepFor = null, ProtectRootStartAsync? protectRootStart = null)
    {
        if (request.Tenant != tenant || request.Done || !IsValidReplyNode(node))
            throw new ArgumentException("A held root start needs an open request of its tenant and an issued reply node.", nameof(request));
        var reply = new DirectReply(request.ReplyAddress(node, early), request.Deadline);
        return protectRootStart is null
            ? AdmitCoreAsync(tenant, operation, spec, null, keepFor, reply, cancellationToken)
            : AdmitProtectedRootAsync(tenant, operation, spec, keepFor, reply, protectRootStart, cancellationToken, cancellationToken);
    }

    private async Task<Receipt?> AdmitCoreAsync(string tenant, string operation, StartSpec spec, long? due,
        TimeSpan? keepFor, DirectReply? reply, CancellationToken cancellationToken)
    {
        RequireCreator(operation, spec);
        var window = ReceiptWindow(deduplicationWindow, keepFor);

        var digest = FoundationRootCreator.OperationDigest(operation);
        var name = tenant + "_" + Guid.NewGuid().ToString("N");
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Start);
        await using var db = create();
        RequirePressureProfile(db);
        var statements = RootAdmissionStatements.For(db);
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        var pin = db.RequiresPinnedRootNamespace
            ? await statements.PinAsync(db, loadIssuer: reply is null, cancellationToken) : null;
        if (reply is not null)
        {
            if (!db.UsesRootReplyProtocol) throw new NotSupportedException("This profile does not hold requests.");
            await EfStore.RequireStoreVersionsAsync(db, cancellationToken);
            if (!await statements.IsBeforeDeadlineAsync(db, reply.Deadline, cancellationToken))
            {
                await transaction.RollbackAsync(cancellationToken);
                return null;
            }
        }
        var issuer = pin?.Issuer ?? await statements.ReadIssuerAsync(db, guarded: lockOrdinaryWrites, cancellationToken);
        var preferred = InstanceRef.Spread(name, issuer.Partitions);
        var actor = InstanceRef.In(attempt?.Place(preferred, issuer.Partitions) ?? preferred, name);
        try { attempt?.Require(actor.Partition); }
        catch (RootAdmissionRefused)
        {
            // Preserve the one-round-trip claim/write on the accepted small-start path. A refused attempt
            // only reads the already installed receipt and has made no change to the store.
            var existing = await statements.ReadStartReceiptAsync(db, pin, tenant, digest, liveOnly: true, cancellationToken);
            if (existing is null) throw;
            return new(existing, true);
        }
        var reference = FoundationRootCreator.ReferenceFor(issuer.Key, tenant, new(actor.Id, 1));
        var windowMs = (long)window.TotalMilliseconds;
        var claimFirst = spec.Input is { Length: > BatchedStartInputCodeUnits };
        if (claimFirst && !await statements.ClaimStartReceiptAsync(db, pin, tenant, digest, reference, windowMs, cancellationToken))
            return await Replay();

        var creator = FoundationRootCreator.Create(actor, operation, digest, spec, due, reply?.Address);
        var fingerprint = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!;
        var (header, payload) = EncodeCreator(creator);
        var fits = FitsEnvelope(header, payload, reply?.Address);

        var write = await statements.WriteStartAsync(db, pin, new(tenant, digest, reference, windowMs, claimFirst,
            creator, fingerprint, fits, header, payload, reply?.Address), cancellationToken);
        if (!write.Claimed) return await Replay();
        if (!fits) throw new MetadataLimitExceeded(nameof(spec), EfStore.RootContentBytes);
        if (!write.Enqueued)
            throw new InvalidOperationException("A generated root start must commit its creator with the receipt.");
        await transaction.CommitAsync(cancellationToken);
        attempt?.Committed();
        return new(reference, false);

        async Task<Receipt> Replay()
        {
            var existing = await statements.ReadStartReceiptAsync(db, pin, tenant, digest, liveOnly: false, cancellationToken)
                ?? throw new InvalidOperationException("The conflicting root receipt no longer exists.");
            await transaction.CommitAsync(cancellationToken);
            return new(existing, true);
        }
    }

    private void RequirePressureProfile(KernelDb db)
    {
        if (pressure is not null && !db.UsesRootDueBacklog)
            throw new StoreFormatException("Admission pressure requires the due-backlog store profile.");
    }

    internal async Task<CreationAddress?> ResolveAsync(string tenant, string reference, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        return await RootAdmissionStatements.For(db).ReadFirstCreationAsync(db, tenant, reference, cancellationToken);
    }

    internal async Task<int> SweepReceiptsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var pinned = db.UsesRootParkOpening ? await EfStore.BeginPinnedRootOperationAsync(db, cancellationToken) : null;
        var removed = await RootAdmissionStatements.For(db).SweepReceiptsAsync(db, cancellationToken);
        if (pinned is not null) await pinned.CommitAsync(cancellationToken);
        return removed;
    }

    internal static bool IsStoredCreator(string? start) => start?.StartsWith(CreatorPrefix, StringComparison.Ordinal) == true;

    internal async Task<Message?> ReadPendingCreatorAsync(string tenant, string reference, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var pinned = await EfStore.BeginPinnedRootOperationAsync(db, cancellationToken);
        return await ReadPendingCreatorAsync(db, tenant, reference, cancellationToken);
    }

    internal static async Task<Message?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference,
        CancellationToken cancellationToken)
    {
        var row = await RootAdmissionStatements.For(db).ReadPendingCreatorAsync(db, tenant, reference, cancellationToken);
        return row is null ? null : DecodeCreator(row, db.UsesRootChildren);
    }

    internal static Message DecodeCreator(MessageEntity row, bool children = false)
    {
        if (row.JobGeneration != 0 || !IsStoredCreator(row.Start) || row.Kind != Kinds.Start || row.Id != "root:" + row.Target || !children && row.Sender is not null)
            throw new StoreException(Failure.Definite, "Invalid PostgreSQL generated root creator.");
        var stored = DurableKeyJson.Read<StoredRoot>(row.Start![CreatorPrefix.Length..]);
        var digest = FoundationRootCreator.OperationDigest(stored.Id);
        var child = row.Sender is not null;
        var validIdentity = child
            ? new InstanceRef(row.Target).ChildAddress && CreationProtocol.IsPhysicalAddress(row.Target) && stored.Spec.Creation?.Intent ==
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.Target))) &&
                (stored.Spec.Parent == row.Sender && stored.Spec.ParentCreation == 1 || stored.Spec.Parent is null && stored.Spec.ParentCreation == 0) &&
                row.ReplyTo is null && row.Due == 0 && !stored.ExplicitZeroDue
            : stored.Spec.Parent is null && stored.Spec.ParentCreation == 0 && stored.Spec.Creation?.Intent == digest;
        if (stored.Spec is not { Creation: { Generation: 1, Previous: 0 } } || !validIdentity ||
            (stored.EscapedInput ? row.Payload is not null : stored.Spec.Input is not null))
            throw new StoreException(Failure.Definite, "Invalid PostgreSQL generated root creation or input.");
        var spec = stored.Spec with { Input = stored.EscapedInput ? stored.Spec.Input : row.Payload };
        return child
            ? new Message(stored.Id, new(row.Target), Kinds.Start, spec.Input, row.Sender, spec, TargetCreation: 1, SenderCreation: 1)
                { BindFoundationChild = true, StorageId = row.Id }
            : FoundationRootCreator.Create(new(row.Target), stored.Id, digest, spec, row.Due != 0 || stored.ExplicitZeroDue ? row.Due : null, row.ReplyTo);
    }
}
