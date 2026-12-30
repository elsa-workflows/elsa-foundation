using Elsa.Mediator.Core.Contracts;
using Elsa.Primitives.Versioning;
using Elsa.Testing;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Filters;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Core.Reconciliation;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Core.Requests;
using Elsa.Workflows.Publishing.Handlers;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Workflows.Publishing.Tests;

/// <summary>
/// Branch coverage for the publish-on-reconcile subscriber. The handler's
/// contract: latest claim per definition, opted-in sources only, deleted never published, a
/// pre-check on the policy-resolved target slot (and only that slot) makes restarts idempotent,
/// one failing definition never stops the rest, and no exception ever escapes <c>Handle</c>
/// (Sequential delivery — a throw would fail shell activation).
/// </summary>
public sealed class PublishReconciledWorkflowVersionsTests
{
    [Fact]
    public async Task Publishes_the_latest_claimed_version_of_an_opted_in_definition()
    {
        var (v1, v2) = (Version("wf-a", "1.0.0", "ver-1"), Version("wf-a", "2.0.0", "ver-2"));
        var sender = new SpySender();
        var handler = NewHandler(sender, definitions: [Definition("wf-a")], versions: [v1, v2]);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0"), Claim("wf-a", "2.0.0")), CancellationToken.None);

        var request = Assert.Single(sender.Sent.OfType<PublishWorkflow>());
        Assert.Equal("ver-2", request.VersionId); // latest by SemVer sort key, one publish per definition
    }

    [Fact]
    public async Task Ignores_claims_whose_source_did_not_request_publication()
    {
        var sender = new SpySender();
        var handler = NewHandler(sender, definitions: [Definition("wf-a")], versions: [Version("wf-a", "1.0.0", "ver-1")]);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0", publishRequested: false)), CancellationToken.None);

        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task Never_publishes_a_deleted_definition()
    {
        var sender = new SpySender();
        var handler = NewHandler(sender, definitions: [Definition("wf-a")], versions: [Version("wf-a", "1.0.0", "ver-1")]);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0", deleted: true)), CancellationToken.None);

        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task Never_publishes_a_definition_soft_deleted_in_the_store()
    {
        // The claim says live, but the store's latest-wins soft-delete already marked it deleted.
        var deleted = Definition("wf-a");
        deleted.DeletedAt = DateTimeOffset.UtcNow;
        var sender = new SpySender();
        var handler = NewHandler(sender, definitions: [deleted], versions: [Version("wf-a", "1.0.0", "ver-1")]);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0")), CancellationToken.None);

        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task Unpublishes_a_definition_its_source_deleted_also_when_the_source_does_not_publish()
    {
        var deleted = Definition("wf-a");
        deleted.DeletedAt = DateTimeOffset.UtcNow;
        var unpublisher = new SpyUnpublisher();
        var handler = NewHandler(new SpySender(), definitions: [deleted], versions: [], unpublisher: unpublisher);

        await handler.Handle(Reconciled(
            Claim("wf-a", "1.0.0", publishRequested: false, deleted: true),
            Claim("wf-a", "2.0.0", publishRequested: false, deleted: true)), CancellationToken.None);

        Assert.Equal(["wf-a"], unpublisher.Unpublished);
    }

    [Fact]
    public async Task Leaves_a_definition_published_when_the_store_ignored_the_sources_deletion()
    {
        var unpublisher = new SpyUnpublisher();
        var handler = NewHandler(new SpySender(), definitions: [Definition("wf-a")], versions: [], unpublisher: unpublisher);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0", deleted: true)), CancellationToken.None);

        Assert.Empty(unpublisher.Unpublished);
    }

    [Fact]
    public async Task A_failed_unpublish_is_logged_and_the_remaining_definitions_continue()
    {
        var deleted = Definition("wf-a");
        deleted.DeletedAt = DateTimeOffset.UtcNow;
        var logger = new RecordingLogger<PublishReconciledWorkflowVersions>();
        var sender = new SpySender();
        var handler = NewHandler(sender, definitions: [deleted, Definition("wf-b")], versions: [Version("wf-b", "1.0.0", "ver-b")],
            logger: logger, unpublisher: new SpyUnpublisher { Fails = true });

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0", deleted: true), Claim("wf-b", "1.0.0")), CancellationToken.None);

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("unpublishing it failed"));
        Assert.Single(sender.Sent.OfType<PublishWorkflow>());
    }

    [Fact]
    public async Task Warns_and_skips_when_the_claimed_version_row_is_missing()
    {
        var logger = new RecordingLogger<PublishReconciledWorkflowVersions>();
        var sender = new SpySender();
        var handler = NewHandler(sender, definitions: [Definition("wf-a")], versions: [], logger: logger);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0")), CancellationToken.None);

        Assert.Empty(sender.Sent);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("no matching version row"));
    }

    [Fact]
    public async Task Warns_and_skips_when_the_definition_is_missing_from_the_store()
    {
        var logger = new RecordingLogger<PublishReconciledWorkflowVersions>();
        var sender = new SpySender();
        var handler = NewHandler(sender, definitions: [], versions: [], logger: logger);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0")), CancellationToken.None);

        Assert.Empty(sender.Sent);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("not found"));
    }

    [Fact]
    public async Task Skips_when_the_slot_already_holds_an_active_publication_of_the_target_version()
    {
        // Restart idempotency: the pre-check avoids even compiling when nothing changed.
        var sender = new SpySender();
        var handler = NewHandler(
            sender,
            definitions: [Definition("wf-a")],
            versions: [Version("wf-a", "1.0.0", "ver-1")],
            slots: [Slot("slot-1", "wf-a", "default", "pub-1", 1, DateTimeOffset.UtcNow)],
            records: [Record("pub-1", "wf-a", "ver-1", PublicationStatus.Active)]);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0")), CancellationToken.None);

        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task Publishes_when_the_active_publication_is_for_an_older_version()
    {
        var sender = new SpySender();
        var handler = NewHandler(
            sender,
            definitions: [Definition("wf-a")],
            versions: [Version("wf-a", "1.0.0", "ver-1"), Version("wf-a", "2.0.0", "ver-2")],
            slots: [Slot("slot-1", "wf-a", "default", "pub-1", 1, DateTimeOffset.UtcNow)],
            records: [Record("pub-1", "wf-a", "ver-1", PublicationStatus.Active)]);

        await handler.Handle(Reconciled(Claim("wf-a", "2.0.0")), CancellationToken.None);

        var request = Assert.Single(sender.Sent.OfType<PublishWorkflow>());
        Assert.Equal("ver-2", request.VersionId);
    }

    [Fact]
    public async Task Publishes_when_only_a_non_target_slot_holds_the_target_version()
    {
        // A side-by-side 'canary' publication of the same version says nothing about the slot the
        // slot-less PublishWorkflow request updates — the default slot here has no publication at all,
        // so skipping on the canary would leave the deployment unpublished (reviewed on #1161).
        var sender = new SpySender();
        var handler = NewHandler(
            sender,
            definitions: [Definition("wf-a")],
            versions: [Version("wf-a", "1.0.0", "ver-1")],
            slots: [Slot("slot-canary", "wf-a", "canary", "pub-canary", 1, DateTimeOffset.UtcNow)],
            records: [Record("pub-canary", "wf-a", "ver-1", PublicationStatus.Active)]);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0")), CancellationToken.None);

        var request = Assert.Single(sender.Sent.OfType<PublishWorkflow>());
        Assert.Equal("ver-1", request.VersionId);
    }

    [Fact]
    public async Task Publishes_when_the_target_slot_still_holds_an_older_version_than_a_non_target_slot()
    {
        // The default slot is stale at v1 while 'canary' already runs v2: the canary must not mask the
        // default slot's staleness.
        var sender = new SpySender();
        var handler = NewHandler(
            sender,
            definitions: [Definition("wf-a")],
            versions: [Version("wf-a", "1.0.0", "ver-1"), Version("wf-a", "2.0.0", "ver-2")],
            slots:
            [
                Slot("slot-1", "wf-a", "default", "pub-1", 1, DateTimeOffset.UtcNow),
                Slot("slot-canary", "wf-a", "canary", "pub-canary", 1, DateTimeOffset.UtcNow)
            ],
            records:
            [
                Record("pub-1", "wf-a", "ver-1", PublicationStatus.Active),
                Record("pub-canary", "wf-a", "ver-2", PublicationStatus.Active)
            ]);

        await handler.Handle(Reconciled(Claim("wf-a", "2.0.0")), CancellationToken.None);

        var request = Assert.Single(sender.Sent.OfType<PublishWorkflow>());
        Assert.Equal("ver-2", request.VersionId);
    }

    [Fact]
    public async Task Skips_when_the_policy_resolved_slot_is_a_non_default_one_holding_the_target_version()
    {
        // A workflow policy whose default slot is 'canary' moves the target: the pre-check follows the
        // policy the publish request will be resolved against, not the literal 'default' name.
        var sender = new SpySender();
        var handler = NewHandler(
            sender,
            definitions: [Definition("wf-a")],
            versions: [Version("wf-a", "1.0.0", "ver-1")],
            slots:
            [
                Slot("slot-1", "wf-a", "default", null, 1, DateTimeOffset.UtcNow),
                Slot("slot-canary", "wf-a", "canary", "pub-canary", 1, DateTimeOffset.UtcNow)
            ],
            records: [Record("pub-canary", "wf-a", "ver-1", PublicationStatus.Active)],
            policies: [new PublicationPolicy("wf-a", PublicationPolicyDefaultAction.ReplaceDefaultSlot, "canary", 1, DateTimeOffset.UtcNow)]);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0")), CancellationToken.None);

        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task Sends_the_publish_request_when_the_policy_cannot_resolve_a_slot()
    {
        // An explicit-slot policy makes the pre-check unresolvable. It is an optimization, not a gate:
        // the request is still sent so PublishWorkflow raises the authoritative 'explicit_slot_required'
        // instead of the handler silently skipping (or throwing) on a policy it does not own.
        var sender = new SpySender();
        var handler = NewHandler(
            sender,
            definitions: [Definition("wf-a")],
            versions: [Version("wf-a", "1.0.0", "ver-1")],
            slots: [Slot("slot-1", "wf-a", "default", "pub-1", 1, DateTimeOffset.UtcNow)],
            records: [Record("pub-1", "wf-a", "ver-1", PublicationStatus.Active)],
            policies: [new PublicationPolicy("wf-a", PublicationPolicyDefaultAction.RequireExplicitSlot, "default", 1, DateTimeOffset.UtcNow)]);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0")), CancellationToken.None);

        Assert.Single(sender.Sent.OfType<PublishWorkflow>());
    }

    [Fact]
    public async Task Publishes_when_the_slots_publication_is_retired_rather_than_active()
    {
        var sender = new SpySender();
        var handler = NewHandler(
            sender,
            definitions: [Definition("wf-a")],
            versions: [Version("wf-a", "1.0.0", "ver-1")],
            slots: [Slot("slot-1", "wf-a", "default", "pub-1", 1, DateTimeOffset.UtcNow)],
            records: [Record("pub-1", "wf-a", "ver-1", PublicationStatus.Retired)]);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0")), CancellationToken.None);

        Assert.Single(sender.Sent.OfType<PublishWorkflow>());
    }

    [Fact]
    public async Task A_failing_definition_is_logged_and_does_not_stop_the_others()
    {
        var logger = new RecordingLogger<PublishReconciledWorkflowVersions>();
        var sender = new SpySender { FailFor = "ver-a" };
        var handler = NewHandler(
            sender,
            definitions: [Definition("wf-a"), Definition("wf-b")],
            versions: [Version("wf-a", "1.0.0", "ver-a"), Version("wf-b", "1.0.0", "ver-b")],
            logger: logger);

        // Must not throw (Sequential delivery: an escape would fail the reconcile pass).
        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0"), Claim("wf-b", "1.0.0")), CancellationToken.None);

        Assert.Contains(sender.Sent.OfType<PublishWorkflow>(), r => r.VersionId == "ver-b");
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("wf-a"));
    }

    [Fact]
    public async Task A_target_slot_owned_by_a_foreign_source_serving_the_same_artifact_is_logged_not_silently_replayed()
    {
        // Before the preflight owner check, PublishWorkflow's same-artifact no-op ran before ownership was
        // consulted and journaled an Active record the slot never pointed at, on every boot. It now refuses
        // with slot_owner_conflict like any other foreign-owned target (reviewed on #1659); reconcile must
        // surface that refusal through its existing catch/log/continue contract rather than treat it as the
        // "replayed unchanged" success it used to be. PublishWorkflowRequestHandlerTests pins that no
        // executable, source reference, or publication record is written for this case.
        var logger = new RecordingLogger<PublishReconciledWorkflowVersions>();
        var conflict = new PublicationActivationException(new PublicationFailure(
            PublicationFailureCodes.SlotOwnerConflict, "slot 'default' is owned by another activation source; it already serves this artifact"));
        var sender = new SpySender { FailFor = "ver-a", FailWith = conflict };
        var handler = NewHandler(
            sender,
            definitions: [Definition("wf-a"), Definition("wf-b")],
            versions: [Version("wf-a", "1.0.0", "ver-a"), Version("wf-b", "1.0.0", "ver-b")],
            logger: logger);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0"), Claim("wf-b", "1.0.0")), CancellationToken.None);

        Assert.Contains(sender.Sent.OfType<PublishWorkflow>(), r => r.VersionId == "ver-b");
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("wf-a") && e.Exception == conflict);
    }

    [Fact]
    public async Task A_target_slot_owned_by_a_foreign_source_serving_a_different_artifact_is_logged_and_processing_continues()
    {
        // This shape already failed at activation before #1659 (a foreign owner serving a different artifact
        // was never a no-op); the preflight change only moves the same refusal ahead of the writes. Reconcile's
        // catch/log/continue must still hold for it, and PublishWorkflowRequestHandlerTests pins that it too now
        // leaves no executable, source reference, or publication record behind.
        var logger = new RecordingLogger<PublishReconciledWorkflowVersions>();
        var conflict = new PublicationActivationException(new PublicationFailure(
            PublicationFailureCodes.SlotOwnerConflict, "slot 'default' is owned by another activation source"));
        var sender = new SpySender { FailFor = "ver-a", FailWith = conflict };
        var handler = NewHandler(
            sender,
            definitions: [Definition("wf-a"), Definition("wf-b")],
            versions: [Version("wf-a", "1.0.0", "ver-a"), Version("wf-b", "1.0.0", "ver-b")],
            logger: logger);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0"), Claim("wf-b", "1.0.0")), CancellationToken.None);

        Assert.Contains(sender.Sent.OfType<PublishWorkflow>(), r => r.VersionId == "ver-b");
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("wf-a") && e.Exception == conflict);
    }

    [Fact]
    public async Task Cancellation_of_the_provided_token_propagates()
    {
        // Host shutdown is not a per-definition failure: the pass must observe cancellation instead
        // of the handler swallowing it and continuing to publish during teardown.
        using var cts = new CancellationTokenSource();
        var sender = new SpySender { FailFor = "ver-a", FailWith = new OperationCanceledException(cts.Token) };
        var handler = NewHandler(sender, definitions: [Definition("wf-a")], versions: [Version("wf-a", "1.0.0", "ver-a")]);
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => handler.Handle(Reconciled(Claim("wf-a", "1.0.0")), cts.Token));
    }

    [Fact]
    public async Task An_OperationCanceledException_without_a_cancelled_token_is_isolated_like_any_failure()
    {
        // A dependency throwing OCE on its own (token not cancelled) is an operational failure, not a
        // shutdown signal — the catch-all fallback keeps shell activation alive (reviewed on #1161).
        var logger = new RecordingLogger<PublishReconciledWorkflowVersions>();
        var sender = new SpySender { FailFor = "ver-a", FailWith = new OperationCanceledException() };
        var handler = NewHandler(
            sender,
            definitions: [Definition("wf-a"), Definition("wf-b")],
            versions: [Version("wf-a", "1.0.0", "ver-a"), Version("wf-b", "1.0.0", "ver-b")],
            logger: logger);

        await handler.Handle(Reconciled(Claim("wf-a", "1.0.0"), Claim("wf-b", "1.0.0")), CancellationToken.None);

        Assert.Contains(sender.Sent.OfType<PublishWorkflow>(), r => r.VersionId == "ver-b");
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("wf-a"));
    }

    [Fact]
    public async Task No_claims_means_no_work()
    {
        var sender = new SpySender();
        var handler = NewHandler(sender, definitions: [], versions: []);

        await handler.Handle(Reconciled(), CancellationToken.None);

        Assert.Empty(sender.Sent);
    }

    private static PublishReconciledWorkflowVersions NewHandler(
        SpySender sender,
        IReadOnlyList<WorkflowDefinition> definitions,
        IReadOnlyList<WorkflowDefinitionVersion> versions,
        IReadOnlyList<WorkflowActivationSlot>? slots = null,
        IReadOnlyList<PublicationRecord>? records = null,
        IReadOnlyList<PublicationPolicy>? policies = null,
        RecordingLogger<PublishReconciledWorkflowVersions>? logger = null,
        SpyUnpublisher? unpublisher = null) =>
        new(
            logger ?? new RecordingLogger<PublishReconciledWorkflowVersions>(),
            new StubDefinitionStore(definitions),
            new StubVersionStore(versions),
            new StubPolicyStore(policies ?? []),
            new PublicationPolicyResolver(),
            new StubActivationAuthority(slots ?? []),
            new StubRecordStore(records ?? []),
            sender,
            unpublisher ?? new SpyUnpublisher(),
            TimeProvider.System);

    private static WorkflowVersionsReconciled Reconciled(params WorkflowVersionSourceClaim[] claims) => new(claims);

    private static WorkflowVersionSourceClaim Claim(string definitionId, string version, bool publishRequested = true, bool deleted = false) =>
        new(definitionId, version, SemVer.ToSortKey(version), "test-source", "Json", publishRequested, deleted);

    private static WorkflowDefinition Definition(string id) => new() { Id = id, Name = id };

    private static WorkflowDefinitionVersion Version(string definitionId, string version, string versionId) =>
        new(definitionId, version) { Id = versionId };

    private static WorkflowActivationSlot Slot(
        string slotId,
        string definitionId,
        string slotName,
        string? activeActivationId,
        long revision,
        DateTimeOffset updatedAt) =>
        new(
            slotId,
            definitionId,
            slotName,
            activeActivationId,
            activeActivationId is null ? null : WorkflowActivationSource.Publishing,
            revision,
            updatedAt);

    private static PublicationRecord Record(string publicationId, string definitionId, string versionId, PublicationStatus status) =>
        new(publicationId, "slot-1", definitionId, versionId, "artifact-x", null, 1, status, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null);

    private sealed class SpyUnpublisher : IWorkflowDefinitionUnpublisher
    {
        public List<string> Unpublished { get; } = [];
        public bool Fails { get; init; }

        public Task EnsureCanUnpublishAsync(IReadOnlyCollection<string> definitionIds, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UnpublishDeletedAsync(IReadOnlyCollection<string> definitionIds, CancellationToken cancellationToken = default)
        {
            if (Fails)
                throw new InvalidOperationException("The slot is owned by another source.");
            Unpublished.AddRange(definitionIds);
            return Task.CompletedTask;
        }
    }

    private sealed class SpySender : IRequestSender
    {
        public List<object> Sent { get; } = [];
        public string? FailFor { get; init; }
        public Exception? FailWith { get; init; }

        public Task<T> Send<T>(IRequest<T> request, CancellationToken cancellationToken = default) where T : notnull
        {
            if (request is PublishWorkflow publish && publish.VersionId == FailFor)
                throw FailWith ?? new InvalidOperationException($"Simulated publish failure for '{publish.VersionId}'.");

            Sent.Add(request);
            if (request is PublishWorkflow p)
                return Task.FromResult((T)(object)View(p.VersionId));
            throw new NotSupportedException("Only PublishWorkflow is exercised by these tests.");
        }

        private static PublishedWorkflowView View(string versionId) => new(
            PublicationId: "pub-new",
            DefinitionId: "wf",
            VersionId: versionId,
            DefinitionVersionId: versionId,
            ArtifactId: "artifact-new",
            SlotName: "default",
            Status: PublicationStatusView.Active,
            SourceReferenceId: "ref-1",
            CreatedAt: DateTimeOffset.UtcNow,
            ActivatedAt: DateTimeOffset.UtcNow,
            RetiredAt: null,
            ArtifactVersion: "1",
            ArtifactHash: "hash",
            RootActivityId: "root",
            NodeCount: 1,
            WasCreated: true);
    }

    private sealed class StubDefinitionStore(IReadOnlyList<WorkflowDefinition> items) : IWorkflowDefinitionStore
    {
        public Task<WorkflowDefinition?> FindByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(items.FirstOrDefault(x => x.Id == id));

        public Task<WorkflowDefinition> GetAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(items.First(x => x.Id == id));

        public Task<IReadOnlyList<WorkflowDefinition>> ListAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
            => Task.FromResult(items);
    }

    private sealed class StubVersionStore(IReadOnlyList<WorkflowDefinitionVersion> items) : IWorkflowDefinitionVersionStore
    {
        public Task<IReadOnlyList<WorkflowDefinitionVersion>> ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<WorkflowDefinitionVersion>>(items.Where(x => x.DefinitionId == definitionId).ToList());

        private const string Unused = "Not exercised by publish-on-reconcile tests.";
        public Task<WorkflowDefinitionVersion> GetAsync(string versionId, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Unused);
        public Task<WorkflowDefinitionVersion?> FindByIdAsync(string versionId, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Unused);
        public Task<WorkflowDefinitionVersion> GetWithDefinitionAsync(string versionId, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Unused);
        public Task<WorkflowDefinitionVersion?> FindLatestVersionAsync(string definitionId, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Unused);
        public Task<bool> ExistsAsync(string definitionId, string semVerSortKey, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Unused);
    }

    private sealed class StubPolicyStore(IReadOnlyList<PublicationPolicy> items) : IPublicationPolicyStore
    {
        public ValueTask<PublicationPolicy?> FindAsync(string? workflowDefinitionId, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(items.FirstOrDefault(x => x.WorkflowDefinitionId == workflowDefinitionId));

        public ValueTask<PublicationPolicyWriteResult> TrySaveAsync(PublicationPolicy policy, long expectedRevision, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Not exercised by publish-on-reconcile tests.");
    }

    private sealed class StubActivationAuthority(IReadOnlyList<WorkflowActivationSlot> items) : IWorkflowActivationAuthority
    {
        public ValueTask<WorkflowActivationSlot?> FindAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(items.FirstOrDefault(x => x.WorkflowDefinitionId == workflowDefinitionId && x.SlotName == slotName));

        // The pre-check is slot-targeted: enumerating every slot of the definition would be the
        // slot-agnostic behaviour this handler must not have.
        private const string Unused = "Not exercised by publish-on-reconcile tests.";
        public ValueTask<IReadOnlyCollection<WorkflowActivationSlot>> ListByDefinitionAsync(string workflowDefinitionId, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Unused);
        public ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Unused);
        public ValueTask<WorkflowActivationTransition> TryDeactivateAsync(string workflowDefinitionId, string slotName, WorkflowActivationSource source, long expectedRevision, DateTimeOffset updatedAt, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Unused);
    }

    private sealed class StubRecordStore(IReadOnlyList<PublicationRecord> items) : IPublicationRecordStore
    {
        public ValueTask<PublicationRecord?> FindAsync(string publicationId, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(items.FirstOrDefault(x => x.PublicationId == publicationId));

        private const string Unused = "Not exercised by publish-on-reconcile tests.";
        public ValueTask SaveAsync(PublicationRecord publication, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Unused);
        public ValueTask<IReadOnlyCollection<PublicationRecord>> ListBySlotAsync(string slotId, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Unused);
        public ValueTask<bool> TryTransitionAsync(PublicationRecord publication, PublicationStatus expectedStatus, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Unused);
    }
}
