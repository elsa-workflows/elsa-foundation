using Elsa.Workflows.Design.Tests.Infrastructure;
using Elsa.Workflows.Publishing.Api.Tests.Support;
using Elsa.Workflows.Publishing.Api.Handlers;
using Elsa.Workflows.Publishing.Api.Requests;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Publishing.Handlers;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Triggers;
using Xunit;
using Microsoft.Extensions.Time.Testing;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>Public behavior tests for Publishing's runtime-owned activation boundary.</summary>
public sealed class PublicationActivationTests
{
    private readonly DateTimeOffset _now = new(2026, 7, 13, 12, 0, 0, TimeSpan.Zero);
    private readonly InMemoryWorkflowActivationAuthority _authority = new();
    private readonly InMemoryPublicationRecordStore _publications = new();
    private readonly InMemoryWorkflowExecutableStore _executables = new();
    private readonly InMemoryWorkflowExecutableSourceReferenceStore _references = new();
    private readonly InMemoryDistributedLockProvider _locks = new();

    [Fact]
    public async Task ConcurrentCandidatesFromTheSameObservedRevisionHaveExactlyOneWinner()
    {
        await SeedActivePublicationAsync("publication-current");
        var activator = NewActivator();
        var first = Candidate("publication-first", expectedSlotRevision: 1);
        var second = Candidate("publication-second", expectedSlotRevision: 1);

        var results = await Task.WhenAll(
            activator.ActivateAsync(await RequestAsync(first)).AsTask(),
            activator.ActivateAsync(await RequestAsync(second)).AsTask());

        Assert.True(results.Any(result => result.Succeeded), string.Join(" | ", results.Select(result =>
            $"{result.Succeeded}:{result.Failure?.Code}:{result.Failure?.Message}")));
        var winner = Assert.Single(results, result => result.Succeeded);
        var loser = Assert.Single(results, result => !result.Succeeded);
        var slot = await _authority.FindAsync("definition-1", "default");
        var old = await _publications.FindAsync("publication-current");
        var losingId = slot!.ActiveActivationId == first.PublicationId ? second.PublicationId : first.PublicationId;
        var losing = await _publications.FindAsync(losingId);

        Assert.Equal(2, slot.Revision);
        Assert.Equal(slot.ActiveActivationId, winner.Publication.PublicationId);
        Assert.Equal("slot_revision_conflict", loser.Failure?.Code);
        Assert.Equal(PublicationStatus.Retired, old!.Status);
        Assert.Equal(PublicationStatus.Failed, losing!.Status);
    }

    [Theory]
    [InlineData(ReferenceState.Missing, 1, PublicationStatus.Failed)]
    [InlineData(ReferenceState.RetiredByFailedActivation, 1, PublicationStatus.Failed)]
    [InlineData(ReferenceState.Retired, 1, PublicationStatus.Retired)] // It served, and its process stopped before it was marked active.
    [InlineData(ReferenceState.Missing, 2, PublicationStatus.Candidate)] // It expects the slot as it is now, so it can still win.
    public async Task AnActivationClosesTheCandidatesThatCannotServeAnymore(ReferenceState reference, long expectedSlotRevision, PublicationStatus expected)
    {
        await SeedActivePublicationAsync("publication-current");
        await SeedAsync("publication-interrupted", PublicationStatus.Candidate, reference, expectedSlotRevision: expectedSlotRevision);

        var result = await NewActivator().ActivateAsync(await RequestAsync(Candidate("publication-next", expectedSlotRevision: 1)));

        Assert.Equal((true, 2L), (result.Succeeded, result.Slot.Revision));
        var interrupted = (await _publications.FindAsync("publication-interrupted"))!;
        Assert.Equal((expected, expected == PublicationStatus.Failed ? PublicationFailureCodes.PublicationInterrupted : null), (interrupted.Status, interrupted.Failure?.Code));
    }

    [Fact]
    public async Task ALosingCandidateThatTheWinnerClosedFirstIsStillReportedAsRefused()
    {
        await SeedActivePublicationAsync("publication-winner");

        var result = await NewActivator(publications: new ClosedByTheWinnerFirst(_publications))
            .ActivateAsync(await RequestAsync(Candidate("publication-loser", expectedSlotRevision: 0)));

        Assert.Equal((false, PublicationFailureCodes.SlotRevisionConflict), (result.Succeeded, result.Failure?.Code));
        Assert.Equal(PublicationFailureCodes.PublicationInterrupted, (await _publications.FindAsync("publication-loser"))!.Failure?.Code);
    }

    [Fact]
    public async Task AlreadyActiveForTheCandidateTheSlotNamesMarksItActive()
    {
        // A retry of a publish that stopped after its slot transition: the slot already names the candidate.
        var interrupted = await SeedAsync("publication-retried", PublicationStatus.Candidate, occupiesSlot: true);

        var result = await NewActivator().ActivateAsync(new(interrupted, Executable(interrupted), Reference(interrupted)));

        Assert.True(result.Succeeded);
        Assert.Equal("publication-retried", result.Publication.PublicationId);
        Assert.Equal(PublicationStatus.Active, result.Publication.Status);
        Assert.Equal("publication-retried", Assert.Single(await ActivePublicationsAsync()).PublicationId);
        Assert.Equal("publication-retried", (await _authority.FindAsync("definition-1", "default"))!.ActiveActivationId);
    }

    [Fact]
    public async Task AlreadyActiveForAnotherPublicationOfTheSameArtifactReturnsThatPublicationAndFailsTheCandidate()
    {
        await SeedActivePublicationAsync("publication-current");
        var twin = TwinOf("publication-current", "publication-twin");

        var result = await NewActivator().ActivateAsync(await RequestAsync(twin));

        Assert.True(result.Succeeded);
        Assert.Equal("publication-current", result.Publication.PublicationId);
        Assert.Equal(PublicationStatus.Active, result.Publication.Status);
        Assert.Null(result.ReplacedPublicationId);
        var failed = await _publications.FindAsync("publication-twin");
        Assert.Equal((PublicationStatus.Failed, PublicationFailureCodes.ArtifactAlreadyServing), (failed!.Status, failed.Failure?.Code));
        Assert.Equal("publication-current", Assert.Single(await ActivePublicationsAsync()).PublicationId);
        Assert.Null(await _references.FindAsync(twin.SourceReferenceId!));
        var slot = await _authority.FindAsync("definition-1", "default");
        Assert.Equal(("publication-current", 1L), (slot!.ActiveActivationId, slot.Revision));
    }

    [Fact]
    public async Task AlreadyActiveForAPublicationThatLagsTheSlotReturnsItOnceTheJournalHasCaughtUp()
    {
        await SeedAsync("publication-current", PublicationStatus.Candidate, occupiesSlot: true);
        var twin = TwinOf("publication-current", "publication-twin");

        var result = await NewActivator().ActivateAsync(await RequestAsync(twin));

        Assert.True(result.Succeeded);
        Assert.Equal("publication-current", result.Publication.PublicationId);
        Assert.Equal(PublicationStatus.Active, (await _publications.FindAsync("publication-current"))!.Status);
        Assert.Equal("publication-current", Assert.Single(await ActivePublicationsAsync()).PublicationId);
    }

    [Fact]
    public async Task AlreadyActiveForASlotAnotherSourceOwnsFailsTheCandidateWithSlotOwnerConflict()
    {
        var owner = WorkflowActivationSource.ArtifactReconciliation("mounted-artifacts");
        await SeedAsync("import:artifact-1", PublicationStatus.Active, occupiesSlot: true, source: owner);
        var twin = TwinOf("import:artifact-1", "publication-twin");

        var result = await NewActivator().ActivateAsync(await RequestAsync(twin));

        Assert.False(result.Succeeded);
        Assert.Equal(PublicationFailureCodes.SlotOwnerConflict, result.Failure?.Code);
        Assert.Equal(PublicationStatus.Failed, result.Publication.Status);
        Assert.Equal("publication-twin", result.Publication.PublicationId);
        Assert.Equal(PublicationStatus.Failed, (await _publications.FindAsync("publication-twin"))!.Status);
        Assert.Equal("import:artifact-1", (await _authority.FindAsync("definition-1", "default"))!.ActiveActivationId);
    }

    [Fact]
    public async Task AlreadyActiveForAPublicationThatIsNotActiveFailsTheCandidateInsteadOfReportingItServing()
    {
        await SeedAsync("publication-current", PublicationStatus.Failed, occupiesSlot: true);
        var twin = TwinOf("publication-current", "publication-twin");

        var result = await NewActivator().ActivateAsync(await RequestAsync(twin));

        Assert.False(result.Succeeded);
        Assert.Equal(PublicationFailureCodes.PublicationActivationFailed, result.Failure?.Code);
        Assert.Equal(PublicationStatus.Failed, (await _publications.FindAsync("publication-twin"))!.Status);
        Assert.Empty(await ActivePublicationsAsync());
    }

    [Fact]
    public async Task ProjectionPreparationFailureLeavesPriorAuthorityUntouched()
    {
        await SeedActivePublicationAsync("publication-current");
        var activator = NewActivator(new ThrowingTriggerIndexer());
        var candidate = Candidate("publication-failing", expectedSlotRevision: 1);

        var result = await activator.ActivateAsync(await RequestAsync(candidate));

        var slot = await _authority.FindAsync("definition-1", "default");
        var current = await _publications.FindAsync("publication-current");
        var failed = await _publications.FindAsync(candidate.PublicationId);
        Assert.False(result.Succeeded);
        Assert.Equal("projection_preparation_failed", result.Failure?.Code);
        Assert.Equal("publication-current", slot!.ActiveActivationId);
        Assert.Equal(1, slot.Revision);
        Assert.Equal(PublicationStatus.Active, current!.Status);
        Assert.Equal(PublicationStatus.Failed, failed!.Status);
    }

    [Theory]
    [InlineData(WorkflowActivationStep.Mapping, "definition_unsupported", "activity-unsupported: Node 'compensate': CompensationScope does not run on this host in release 1.")]
    [InlineData(WorkflowActivationStep.ServingCheck, "trigger_conflict", "Definitions 'orders' and 'billing' both start on POST /orders; a route starts one workflow.")]
    public async Task A_engine_hosts_refusal_fails_the_candidate_with_its_own_code(WorkflowActivationStep step, string code, string diagnostic)
    {
        var candidate = Candidate("publication-refused", expectedSlotRevision: 0);
        var activator = new PublicationActivator(new RefusingCoordinator(NewCoordinator(), step, diagnostic), _publications, _authority, _references, new FakeTimeProvider(_now));

        var result = await activator.ActivateAsync(await RequestAsync(candidate));

        Assert.False(result.Succeeded);
        Assert.Equal((code, diagnostic), (result.Failure?.Code, result.Failure?.Message));
        Assert.Equal(PublicationStatus.Failed, (await _publications.FindAsync(candidate.PublicationId))!.Status);
    }

    /// <summary>A coordinator that refuses each activation at <paramref name="step"/>, as an engine host's does before anything is minted.</summary>
    private sealed class RefusingCoordinator(IWorkflowActivationCoordinator inner, WorkflowActivationStep step, string diagnostic) : IWorkflowActivationCoordinator
    {
        public async ValueTask<WorkflowActivationResult> ActivateAsync(WorkflowActivationCommand command, CancellationToken cancellationToken = default) =>
            new(false, WorkflowActivationOutcome.Failed,
                await inner.EnsureServingAsync(command.Executable.Identity.DefinitionId, command.SlotName, cancellationToken) is { } current ? current.Slot : null!,
                Diagnostic: diagnostic, FailedStep: step);

        public ValueTask<WorkflowActivationResult> DeactivateAsync(WorkflowDeactivationCommand command, CancellationToken cancellationToken = default) =>
            inner.DeactivateAsync(command, cancellationToken);

        public ValueTask<WorkflowActivationResult> ActivateMaterialAsync(WorkflowMaterialActivationCommand command, CancellationToken cancellationToken = default) =>
            inner.ActivateMaterialAsync(command, cancellationToken);

        public ValueTask<WorkflowActivationResult> DeactivateMaterialAsync(WorkflowMaterialDeactivationCommand command, CancellationToken cancellationToken = default) =>
            inner.DeactivateMaterialAsync(command, cancellationToken);

        public ValueTask<WorkflowActivationResult> EnsureServingAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken = default) =>
            inner.EnsureServingAsync(workflowDefinitionId, slotName, cancellationToken);
    }

    [Fact]
    public async Task UnpublishClearsAuthorityRetiresJournalAndReference()
    {
        await SeedActivePublicationAsync("publication-current");
        var handler = new UnpublishPublicationSlotRequestHandler(
            _authority,
            NewCoordinator(),
            _publications,
            _executables,
            _references,
            _locks,
            new FakeTimeProvider(_now));

        var slot = await handler.Handle(new UnpublishPublicationSlot("definition-1", "default"), CancellationToken.None);

        var publication = await _publications.FindAsync("publication-current");
        var reference = await _references.FindAsync(WorkflowActivationReferenceIdentity.Create("publication-current"));
        Assert.Null(slot.ActiveActivationId);
        Assert.Equal(PublicationStatus.Retired, publication!.Status);
        Assert.Equal("publication-unpublished", reference!.DeletedReason);
    }

    [Fact]
    public async Task UnpublishRefusesForeignActivationWithoutMovingAuthority()
    {
        var owner = WorkflowActivationSource.ArtifactReconciliation("mounted-artifacts");
        var activated = await _authority.TryActivateAsync(new WorkflowActivationSlotRequest(
            "definition-1", "default", "import:artifact-1", owner, 0, _now));
        Assert.True(activated.Succeeded);

        var handler = new UnpublishPublicationSlotRequestHandler(
            _authority,
            NewCoordinator(),
            _publications,
            _executables,
            _references,
            _locks,
            new FakeTimeProvider(_now));
        var refusal = await Assert.ThrowsAsync<PublicationActivationException>(() =>
            handler.Handle(new UnpublishPublicationSlot("definition-1", "default"), CancellationToken.None));

        Assert.Equal("slot_owner_conflict", refusal.Code);
        var slot = await _authority.FindAsync("definition-1", "default");
        Assert.Equal("import:artifact-1", slot!.ActiveActivationId);
        Assert.Equal(owner, slot.Source);
        Assert.Equal(activated.Slot.Revision, slot.Revision);
    }

    [Fact]
    public async Task UnpublishRetiresARecordThatIsStillACandidateAndTheActivePublicationItReplaced()
    {
        // A process that stopped after the slot transition: the slot names the candidate, which nothing has completed.
        await SeedAsync("publication-old", PublicationStatus.Active, ReferenceState.Retired);
        await SeedAsync("publication-new", PublicationStatus.Candidate, occupiesSlot: true);
        var handler = new UnpublishPublicationSlotRequestHandler(
            _authority,
            NewCoordinator(),
            _publications,
            _executables,
            _references,
            _locks,
            new FakeTimeProvider(_now));

        var slot = await handler.Handle(new UnpublishPublicationSlot("definition-1", "default"), CancellationToken.None);

        Assert.Null(slot.ActiveActivationId);
        var unpublished = await _publications.FindAsync("publication-new");
        Assert.Equal((PublicationStatus.Retired, (DateTimeOffset?)_now, (DateTimeOffset?)_now), (unpublished!.Status, unpublished.ActivatedAt, unpublished.RetiredAt));
        Assert.Equal(PublicationStatus.Retired, (await _publications.FindAsync("publication-old"))!.Status);
        Assert.Equal("publication-unpublished", (await _references.FindAsync(WorkflowActivationReferenceIdentity.Create("publication-new")))!.DeletedReason);
    }

    [Fact]
    public async Task CompletionMarksARetiredPublicationTheSlotNamesAgainActive()
    {
        await SeedAsync("publication-handed-back", PublicationStatus.Retired, occupiesSlot: true);

        var completion = await NewActivator().CompleteAsync("definition-1", "default");

        Assert.True(completion.Succeeded);
        var publication = await _publications.FindAsync("publication-handed-back");
        Assert.Equal(publication, completion.Publication);
        Assert.Equal((PublicationStatus.Active, _now, (DateTimeOffset?)null), (publication!.Status, publication.ActivatedAt, publication.RetiredAt));
    }

    [Fact]
    public async Task CompletionRetiresARetiredPublicationAgainWhenTheSlotMovedOnAfterItWasMarkedActive()
    {
        await SeedAsync("publication-handed-back", PublicationStatus.Retired, occupiesSlot: true);
        // The first read of the slot is the check that it serves; the second is the one after the mark.
        var activator = NewActivator(authority: new MovesSlotBeforeRead(_authority, readNumber: 2, () => OccupySlotAsync("publication-successor")));

        var completion = await activator.CompleteAsync("definition-1", "default");

        Assert.True(completion.Succeeded);
        var publication = await _publications.FindAsync("publication-handed-back");
        Assert.Equal(publication, completion.Publication);
        Assert.Equal((PublicationStatus.Retired, (DateTimeOffset?)_now, (DateTimeOffset?)_now), (publication!.Status, publication.ActivatedAt, publication.RetiredAt));
    }

    [Fact]
    public async Task CompletionLeavesACandidateAloneWhenTheSlotMovesDuringIt()
    {
        await SeedAsync("publication-new", PublicationStatus.Candidate, occupiesSlot: true);
        await SeedAsync("publication-old", PublicationStatus.Active);
        var activator = NewActivator(authority: new MovesSlotBeforeRead(_authority, readNumber: 1, () => OccupySlotAsync("publication-successor")));

        var completion = await activator.CompleteAsync("definition-1", "default");

        Assert.True(completion.Succeeded);
        Assert.Equal(PublicationStatus.Candidate, completion.Publication!.Status);
        Assert.Equal(PublicationStatus.Candidate, (await _publications.FindAsync("publication-new"))!.Status);
        Assert.Equal(PublicationStatus.Active, (await _publications.FindAsync("publication-old"))!.Status);
    }

    [Fact]
    public async Task CompletionLeavesTheJournalOfASlotAnotherSourceOwnsAlone()
    {
        await SeedAsync("import:artifact-1", PublicationStatus.Candidate, occupiesSlot: true, source: WorkflowActivationSource.ArtifactReconciliation("mounted-artifacts"));

        var completion = await NewActivator().CompleteAsync("definition-1", "default");

        Assert.True(completion.Succeeded);
        Assert.Null(completion.Publication);
        Assert.Equal(PublicationStatus.Candidate, (await _publications.FindAsync("import:artifact-1"))!.Status);
    }

    [Theory]
    [InlineData(PublicationStatus.Failed, ReferenceState.Live)]
    [InlineData(PublicationStatus.Candidate, ReferenceState.RetiredByFailedActivation)]
    [InlineData(PublicationStatus.Candidate, ReferenceState.Retired)]
    [InlineData(PublicationStatus.Candidate, ReferenceState.Missing)]
    public async Task CompletionLeavesAPublicationThatCannotServeAlone(PublicationStatus status, ReferenceState reference)
    {
        var before = await SeedAsync("publication-new", status, reference, occupiesSlot: true);
        await SeedAsync("publication-old", PublicationStatus.Active, ReferenceState.Retired);

        var completion = await NewActivator().CompleteAsync("definition-1", "default");

        Assert.True(completion.Succeeded);
        Assert.Equal(before, await _publications.FindAsync("publication-new"));
        Assert.Equal(PublicationStatus.Active, (await _publications.FindAsync("publication-old"))!.Status);
    }

    [Theory]
    [InlineData(ReferenceState.Live, PublicationStatus.Active)]
    [InlineData(ReferenceState.RetiredByFailedActivation, PublicationStatus.Active)]
    [InlineData(ReferenceState.Retired, PublicationStatus.Retired)]
    [InlineData(ReferenceState.Missing, PublicationStatus.Retired)]
    public async Task CompletionRetiresAnotherActivePublicationOnlyWhenTheRuntimeRetiredItsActivation(ReferenceState siblingReference, PublicationStatus expected)
    {
        await SeedAsync("publication-sibling", PublicationStatus.Active, siblingReference);
        await SeedAsync("publication-new", PublicationStatus.Candidate, occupiesSlot: true);

        await NewActivator().CompleteAsync("definition-1", "default");

        Assert.Equal(PublicationStatus.Active, (await _publications.FindAsync("publication-new"))!.Status);
        Assert.Equal(expected, (await _publications.FindAsync("publication-sibling"))!.Status);
    }

    [Fact]
    public async Task ParallelCompletionsConvergeToOneJournalState()
    {
        await SeedAsync("publication-old", PublicationStatus.Active, ReferenceState.Retired);
        await SeedAsync("publication-new", PublicationStatus.Candidate, occupiesSlot: true);
        var activator = NewActivator();

        var completions = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => Task.Run(() => activator.CompleteAsync("definition-1", "default").AsTask())));

        Assert.All(completions, completion => Assert.True(completion.Succeeded));
        Assert.All(completions, completion => Assert.Equal("publication-new", completion.Publication!.PublicationId));
        Assert.Equal(PublicationStatus.Active, (await _publications.FindAsync("publication-new"))!.Status);
        Assert.Equal(PublicationStatus.Retired, (await _publications.FindAsync("publication-old"))!.Status);
    }

    [Fact]
    public async Task UnpublishLeavesAPublicationThatWonTheSlotAfterTheDeactivationActive()
    {
        await SeedAsync("publication-current", PublicationStatus.Active, occupiesSlot: true);
        // A publish that won the slot in between: active with a live reference, and the slot no longer names the record.
        var winner = await SeedAsync("publication-winner", PublicationStatus.Active);

        await NewUnpublisher().Handle(new UnpublishPublicationSlot("definition-1", "default"), CancellationToken.None);

        Assert.Equal(PublicationStatus.Retired, (await _publications.FindAsync("publication-current"))!.Status);
        Assert.Equal(winner, await _publications.FindAsync("publication-winner"));
    }

    [Fact]
    public async Task UnpublishLeavesRecordsOfAnotherSlotAndNonActiveSiblingsAlone()
    {
        await SeedAsync("publication-current", PublicationStatus.Active, occupiesSlot: true);
        var failed = await SeedAsync("publication-failed", PublicationStatus.Failed, ReferenceState.Retired);
        var candidate = await SeedAsync("publication-candidate", PublicationStatus.Candidate, ReferenceState.Retired);
        var otherSlot = Record("publication-other-slot", 0, PublicationStatus.Active, _now) with
        {
            SlotId = WorkflowActivationSlotIdentity.Create("definition-1", "other"),
            SlotName = "other"
        };
        await _publications.SaveAsync(otherSlot);

        await NewUnpublisher().Handle(new UnpublishPublicationSlot("definition-1", "default"), CancellationToken.None);

        Assert.Equal(PublicationStatus.Retired, (await _publications.FindAsync("publication-current"))!.Status);
        Assert.Equal(failed, await _publications.FindAsync("publication-failed"));
        Assert.Equal(candidate, await _publications.FindAsync("publication-candidate"));
        Assert.Equal(otherSlot, await _publications.FindAsync("publication-other-slot"));
    }

    private async Task<IReadOnlyList<PublicationRecord>> ActivePublicationsAsync() =>
        (await _publications.ListBySlotAsync(SlotId)).Where(publication => publication.Status == PublicationStatus.Active).ToList();

    /// <summary>A candidate for the artifact <paramref name="publicationId"/> publishes, as a second publish of the same version would mint.</summary>
    private PublicationRecord TwinOf(string publicationId, string twinId)
    {
        var original = Record(publicationId, 1, PublicationStatus.Candidate, activatedAt: null);
        return Record(twinId, 1, PublicationStatus.Candidate, activatedAt: null) with
        {
            WorkflowDefinitionVersionId = original.WorkflowDefinitionVersionId,
            ArtifactId = original.ArtifactId
        };
    }

    private UnpublishPublicationSlotRequestHandler NewUnpublisher() =>
        new(_authority, NewCoordinator(), _publications, _executables, _references, _locks, new FakeTimeProvider(_now));

    private PublicationActivator NewActivator(IWorkflowTriggerIndexer? indexer = null, IWorkflowActivationAuthority? authority = null, IPublicationRecordStore? publications = null) =>
        new(NewCoordinator(indexer), publications ?? _publications, authority ?? _authority, _references, new FakeTimeProvider(_now));

    // These tests follow the journal. The switch moves the slot and references against a no-op trigger projection.
    private WorkflowActivationCoordinator NewCoordinator(IWorkflowTriggerIndexer? indexer = null) =>
        new(
            _authority,
            ActivationSwitchDecoration.Create(_authority, _references, new FakeTimeProvider(_now)),
            _references,
            TestRootWriteLeases.Create(_executables),
            new FakeTimeProvider(_now),
            indexer ?? new NoopTriggerIndexer(),
            new NoopTriggerBindingStore());

    private async Task<PublicationActivationRequest> RequestAsync(PublicationRecord candidate)
    {
        var executable = Executable(candidate);
        await _executables.SaveAsync(executable);
        return new(candidate, executable, Reference(candidate));
    }

    private static readonly string SlotId = WorkflowActivationSlotIdentity.Create("definition-1", "default");

    /// <summary>What the runtime has done to a publication's source reference.</summary>
    public enum ReferenceState
    {
        Live,
        Retired,
        RetiredByFailedActivation,
        Missing
    }

    /// <summary>Seeds a record, its executable and its source reference, and optionally has the slot name it.</summary>
    private async Task<PublicationRecord> SeedAsync(
        string publicationId,
        PublicationStatus status,
        ReferenceState reference = ReferenceState.Live,
        bool occupiesSlot = false,
        WorkflowActivationSource? source = null,
        long expectedSlotRevision = 0)
    {
        var record = Record(publicationId, expectedSlotRevision, status, status is PublicationStatus.Active or PublicationStatus.Retired ? _now : null) with
        {
            RetiredAt = status == PublicationStatus.Retired ? _now : null
        };
        await _publications.SaveAsync(record);
        await _executables.SaveAsync(Executable(record));
        if (reference != ReferenceState.Missing)
        {
            await _references.SaveAsync(Reference(record));
            if (reference != ReferenceState.Live)
                await _references.RetireAsync(
                    record.SourceReferenceId!,
                    _now,
                    reference == ReferenceState.RetiredByFailedActivation ? WorkflowActivationSwitchRules.NotServingRetireReason : "activation-replaced");
        }

        if (occupiesSlot)
            await OccupySlotAsync(publicationId, source);
        return record;
    }

    private async Task OccupySlotAsync(string publicationId, WorkflowActivationSource? source = null)
    {
        var revision = (await _authority.FindAsync("definition-1", "default"))?.Revision ?? 0;
        var transition = await _authority.TryActivateAsync(new WorkflowActivationSlotRequest(
            "definition-1", "default", publicationId, source ?? WorkflowActivationSource.Publishing, revision, _now));
        Assert.True(transition.Succeeded);
    }

    /// <summary>The activation that won the slot closes a candidate just before its own activation does.</summary>
    private sealed class ClosedByTheWinnerFirst(IPublicationRecordStore inner) : IPublicationRecordStore
    {
        public async ValueTask<bool> TryTransitionAsync(PublicationRecord publication, PublicationStatus expectedStatus, CancellationToken cancellationToken = default)
        {
            await inner.TryTransitionAsync(publication with { Failure = new(PublicationFailureCodes.PublicationInterrupted, "closed") }, expectedStatus, cancellationToken);
            return await inner.TryTransitionAsync(publication, expectedStatus, cancellationToken);
        }

        public ValueTask SaveAsync(PublicationRecord publication, CancellationToken cancellationToken = default) => inner.SaveAsync(publication, cancellationToken);
        public ValueTask<PublicationRecord?> FindAsync(string publicationId, CancellationToken cancellationToken = default) => inner.FindAsync(publicationId, cancellationToken);
        public ValueTask<IReadOnlyCollection<PublicationRecord>> ListBySlotAsync(string slotId, CancellationToken cancellationToken = default) => inner.ListBySlotAsync(slotId, cancellationToken);
    }

    /// <summary>Moves the slot just before the authority's <c>readNumber</c>th read, as another node's activation would.</summary>
    private sealed class MovesSlotBeforeRead(IWorkflowActivationAuthority inner, int readNumber, Func<Task> move) : IWorkflowActivationAuthority
    {
        private int _reads;

        public async ValueTask<WorkflowActivationSlot?> FindAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _reads) == readNumber)
                await move();
            return await inner.FindAsync(workflowDefinitionId, slotName, cancellationToken);
        }

        public ValueTask<IReadOnlyCollection<WorkflowActivationSlot>> ListByDefinitionAsync(string workflowDefinitionId, CancellationToken cancellationToken = default) =>
            inner.ListByDefinitionAsync(workflowDefinitionId, cancellationToken);

        public ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default) =>
            inner.TryActivateAsync(request, cancellationToken);

        public ValueTask<WorkflowActivationTransition> TryDeactivateAsync(
            string workflowDefinitionId,
            string slotName,
            WorkflowActivationSource source,
            long expectedRevision,
            DateTimeOffset updatedAt,
            CancellationToken cancellationToken = default) =>
            inner.TryDeactivateAsync(workflowDefinitionId, slotName, source, expectedRevision, updatedAt, cancellationToken);
    }

    private async Task SeedActivePublicationAsync(string publicationId)
    {
        var record = Record(publicationId, 0, PublicationStatus.Active, _now);
        await _publications.SaveAsync(record);
        await _references.SaveAsync(Reference(record));
        await _executables.SaveAsync(Executable(record));
        var transition = await _authority.TryActivateAsync(new WorkflowActivationSlotRequest(
            "definition-1", "default", publicationId, WorkflowActivationSource.Publishing, 0, _now));
        Assert.True(transition.Succeeded);
    }

    private PublicationRecord Candidate(string publicationId, long expectedSlotRevision) =>
        Record(publicationId, expectedSlotRevision, PublicationStatus.Candidate, activatedAt: null);

    private PublicationRecord Record(string publicationId, long expectedSlotRevision, PublicationStatus status, DateTimeOffset? activatedAt) =>
        new(
            publicationId,
            WorkflowActivationSlotIdentity.Create("definition-1", "default"),
            "definition-1",
            $"version-{publicationId}",
            $"artifact-{publicationId}",
            WorkflowActivationReferenceIdentity.Create(publicationId),
            expectedSlotRevision,
            status,
            _now,
            activatedAt,
            RetiredAt: null,
            Failure: null,
            SlotName: "default");

    private static WorkflowExecutable Executable(PublicationRecord record) =>
        TestExecutable.Create(TestExecutable.Identity(
            record.ArtifactId,
            "sha256:hash",
            record.WorkflowDefinitionId,
            record.WorkflowDefinitionVersionId));

    private WorkflowExecutableSourceReference Reference(PublicationRecord record) =>
        new(
            record.SourceReferenceId!,
            record.ArtifactId,
            WorkflowExecutableSourceKinds.WorkflowDefinitionVersion,
            record.WorkflowDefinitionVersionId,
            "1.0.0",
            record.WorkflowDefinitionId,
            record.WorkflowDefinitionVersionId,
            "1.0.0",
            _now,
            _now,
            WorkflowExecutableReferenceScope.Published,
            ActivationId: record.PublicationId,
            SlotId: record.SlotId);

    private sealed class NoopTriggerIndexer : IWorkflowTriggerIndexer
    {
        public ValueTask<IReadOnlyCollection<WorkflowTriggerBinding>> IndexAsync(
            WorkflowExecutable executable,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyCollection<WorkflowTriggerBinding>>([]);

        public ValueTask<IReadOnlyCollection<WorkflowTriggerBinding>> PrepareActivationAsync(
            WorkflowExecutable executable,
            string activationId,
            string slotId,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyCollection<WorkflowTriggerBinding>>([]);
    }

    private sealed class ThrowingTriggerIndexer : IWorkflowTriggerIndexer
    {
        public ValueTask<IReadOnlyCollection<WorkflowTriggerBinding>> IndexAsync(
            WorkflowExecutable executable,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<IReadOnlyCollection<WorkflowTriggerBinding>>(
                new InvalidOperationException("Candidate trigger projection could not be prepared."));

        public ValueTask<IReadOnlyCollection<WorkflowTriggerBinding>> PrepareActivationAsync(
            WorkflowExecutable executable,
            string activationId,
            string slotId,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<IReadOnlyCollection<WorkflowTriggerBinding>>(
                new InvalidOperationException("Candidate trigger projection could not be prepared."));
    }

    private sealed class NoopTriggerBindingStore : IWorkflowTriggerBindingStore
    {
        public ValueTask<WorkflowTriggerBinding> SaveAsync(
            WorkflowTriggerBinding binding,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(binding);

        public ValueTask PrepareActivationAsync(
            string activationId,
            IReadOnlyCollection<WorkflowTriggerBinding> bindings,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask ActivateAsync(
            string activationId,
            string? replacedActivationId,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask<WorkflowActivationProjectionState> FindActivationStateAsync(
            string activationId,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(WorkflowActivationProjectionState.Active);

        public ValueTask<IReadOnlyCollection<string>> ListServingActivationIdsAsync(
            string slotId,
            CancellationToken cancellationToken = default) => ValueTask.FromResult<IReadOnlyCollection<string>>([]);

        public ValueTask DeleteByActivationAsync(
            string activationId,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask<int> DeleteByArtifactAsync(
            string artifactId,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(0);

        public ValueTask<WorkflowTriggerBindingPage> ListByActivationAsync(
            WorkflowTriggerBindingActivationPageQuery query,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new WorkflowTriggerBindingPage(query, [], 0, null));

        public ValueTask<WorkflowTriggerBindingPage> ListByStimulusAsync(
            WorkflowTriggerBindingPageQuery query,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new WorkflowTriggerBindingPage(query, [], 0, null));

        public ValueTask<WorkflowTriggerBindingPage> ListByArtifactAsync(
            WorkflowTriggerBindingArtifactPageQuery query,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new WorkflowTriggerBindingPage(query, [], 0, null));

        public ValueTask<WorkflowTriggerBindingPage> ListByStimulusTypeAsync(
            WorkflowTriggerBindingTypePageQuery query,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new WorkflowTriggerBindingPage(query, [], 0, null));
    }
}
