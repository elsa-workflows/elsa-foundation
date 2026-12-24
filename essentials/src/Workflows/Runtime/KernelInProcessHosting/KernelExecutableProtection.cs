using System.Data.Common;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.Services.Executables;
using Kernel.EntityFramework;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Hosting;
using Kernel.WorkflowActor;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.KernelHosting;

internal sealed class KernelExecutableProtection(IServiceScopeFactory scopes, PersistenceScope scope, BoundScope actors,
    KernelServing serving, KernelShellStorage foundation, TimeProvider clock, ILogger<KernelExecutableProtection> logger,
    BoundScope? testActors = null)
{
    private const int PageSize = 32;
    private static readonly TimeSpan CleanupCadence = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan OperationBudget = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HeldRetryDelay = TimeSpan.FromMilliseconds(200);
    // A superseded protection row is released no earlier than this after its supersession (#6350). It outlasts the
    // budget of a start that passed its check just before the switch, and a prepared start that selected the executable
    // stays visible to the presence read through its preparation row until its birth or its deadline.
    internal static readonly TimeSpan ReleaseGrace = TimeSpan.FromHours(1);
    private IPreparedRootStartHandoff? _presence;
    private bool _presenceUnavailable;
    private DateTimeOffset _presenceRetryAt;
    // The release pass sweeps the superseded rows a page per cleanup tick, and starts a new sweep at most this often, so a
    // row that a parked run keeps is read once per sweep and never holds back the rows after it.
    private static readonly TimeSpan ReleaseSweepCadence = TimeSpan.FromMinutes(1);
    private string? _releaseCursor;
    private DateTimeOffset _nextReleaseSweep;
    private sealed record SharedAdmission(Func<SharedStoreTransaction, CancellationToken, ValueTask<bool>> Write, Func<bool>? CanCommit, CancellationToken Caller);

    internal async Task RequireAsync(CancellationToken token)
    {
        await using var runtime = await scopes.CreateAsyncScopeAsync(scope);
        _ = runtime.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinScanStore>();
        var store = runtime.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinStore>();
        _ = await store.ReadOpenTailAsync(scope, token);
        if (foundation.AtomicAdmission &&
            (foundation.AtomicAdmissionConnectionString is not { } connection ||
             store is not IAtomicPublishedExecutablePins atomic || !atomic.CanShareTransaction(connection)))
            throw new InvalidOperationException(KernelShellStorage.SameConnectionRequired);
    }

    internal async ValueTask<ChildBirthProtectionOutcome> ProtectAsync(IReadOnlyList<PendingChildBirth> births, CancellationToken token)
    {
        var pins = new List<RuntimeKernelExecutablePin>();
        var attached = new List<(RuntimeKernelExecutablePin Pin, WorkflowTestStart Test, PendingChildParent Parent, KernelExecutableSelection Selection)>();
        foreach (var birth in births)
        {
            if (scope.Value != actors.Tenant) return ChildBirthProtectionOutcome.Refused;
            if (birth.Tenant == actors.Tenant && birth.Parent is null && KernelExecutableSelection.IsDetachedWork(birth.Type, birth.TypeData))
                continue;
            if (KernelExecutableSelection.Read(birth.Type, birth.TypeData) is not { } selected)
                return ChildBirthProtectionOutcome.Refused;
            if (selected.TestStart is { } test)
            {
                if (!foundation.TakesAttachedTestRuns || testActors is not { IsHostIsolated: true } isolated || birth.Tenant != isolated.Tenant ||
                    birth.Parent is not { } parent || selected.Executable is not { } child ||
                    KernelExecutableSelection.Read(parent.Type, parent.TypeData) is not
                        { Executable: not null, TestStart: { } parentTest } parentSelection ||
                    parent.IsRoot != (parentTest.RootActor is null) ||
                    test != (parentTest with { RootActor = parentTest.RootActor ?? parent.Actor.Id }))
                    return ChildBirthProtectionOutcome.Refused;
                attached.Add((new(scope, actors.Tenant, birth.Actor.Id, child, birth.Issuance) { IsolatedTenant = isolated.Tenant },
                    test, parent, parentSelection));
                continue;
            }
            if (birth.Tenant != actors.Tenant) return ChildBirthProtectionOutcome.Refused;
            if (selected.Executable is { } exact)
                pins.Add(new(scope, actors.Tenant, birth.Actor.Id, exact, birth.Issuance));
            else if (!serving.IsHostWorkflow(selected.Workflow, selected.Definition))
                return ChildBirthProtectionOutcome.Refused;
        }

        try
        {
            foreach (var batch in pins.Chunk(RuntimeStorePageRequest.MaximumLimit))
                if (!await TryPinAsync(batch, token)) return ChildBirthProtectionOutcome.Stale;
            foreach (var child in attached)
                if (!await TryPinTestRunChildAsync(child.Pin, child.Test, child.Parent, child.Selection, token))
                    return ChildBirthProtectionOutcome.Stale;
            return ChildBirthProtectionOutcome.Protected;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return ChildBirthProtectionOutcome.Retry;
        }
        catch (Exception error) when (error is WorkflowExecutableRootWriteLeaseLostException or WorkflowExecutableRootWriteLeaseUnavailableException or
            TimeoutException or DbException { IsTransient: true })
        {
            logger.LogWarning(error, "Child executable protection will retry for tenant {Tenant}.", actors.Tenant);
            return ChildBirthProtectionOutcome.Retry;
        }
        catch (Exception error) when (error is WorkflowExecutableDependencyGraphException or InvalidDataException)
        {
            logger.LogWarning(error, "Child executable protection refused a selected identity for tenant {Tenant}.", actors.Tenant);
            return ChildBirthProtectionOutcome.Refused;
        }
    }

    private async ValueTask<bool> TryPinTestRunChildAsync(RuntimeKernelExecutablePin pin, WorkflowTestStart test,
        PendingChildParent parent, KernelExecutableSelection selected, CancellationToken token)
    {
        using var bounded = Limit(token);
        await using var runtime = await scopes.CreateAsyncScopeAsync(scope);
        var services = runtime.ServiceProvider;
        if (await ReadTestRunAuthorityAsync(services, test, bounded.Token) is not { } authority ||
            authority.Current.IsolatedActor is not { } root || root.ActorReference != test.RootActor)
            return false;
        if (parent.IsRoot && (authority.Source.ArtifactId != selected.Workflow || authority.Source.DefinitionId != selected.Definition))
            throw new InvalidDataException("The attached Test Run child's parent does not match the root executable source.");
        var material = await services.GetRequiredService<IWorkflowExecutableStore>().FindAsync(selected.Workflow, bounded.Token);
        if (material is null || material.Identity != selected.Executable ||
            !material.Dependencies.Any(dependency => dependency.ArtifactId == pin.Executable.ArtifactId &&
                dependency.ArtifactHash == pin.Executable.ArtifactHash))
            throw new InvalidDataException("The attached Test Run child is not an exact dependency of its parent executable.");
        return await services.GetRequiredService<IRuntimeKernelExecutablePinStore>()
            .TryPinAttachedTestRunAsync(pin, authority.Current.Scope, authority.Source, root, bounded.Token);
    }

    internal async ValueTask<bool> ProtectHeldStartAsync(PendingRootStart start, CancellationToken token)
    {
        if (scope.Value != actors.Tenant ||
            KernelExecutableSelection.Read(start.Type, start.TypeData) is not { } selected)
            return false;
        var selectedTenant = selected.TestStart is null ? actors : testActors;
        if (selectedTenant is null || selectedTenant.Tenant != start.Tenant) return false;

        if (selected.Executable is not { } expected) return serving.IsHostWorkflow(selected.Workflow, selected.Definition);
        RuntimeKernelExecutablePin[] pins = [new(scope, actors.Tenant, start.Actor.Id, expected, start.Issuance)
        {
            IsolatedTenant = selected.TestStart is null ? null : selectedTenant.Tenant
        }];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return await TryPinAsync(pins, token, selected); }
            catch (Exception error) when (error is WorkflowExecutableDependencyGraphException or InvalidDataException)
            {
                logger.LogWarning(error, "Held executable protection refused the selected identity for tenant {Tenant}.", actors.Tenant);
                return false;
            }
            catch (Exception error) when (error is WorkflowExecutableRootWriteLeaseLostException or WorkflowExecutableRootWriteLeaseUnavailableException ||
                IsTransientHeldStorageFailure(error))
            {
                token.ThrowIfCancellationRequested();
                logger.LogDebug(error, "Held executable protection will retry for tenant {Tenant}.", actors.Tenant);
                await Task.Delay(HeldRetryDelay, clock, token);
            }
        }
    }

    internal ValueTask<bool> ProtectAndCommitAsync(PendingRootStart start,
        Func<SharedStoreTransaction, CancellationToken, ValueTask<bool>> write, CancellationToken token, CancellationToken caller) =>
        ProtectAndCommitAsync([start], write, null, token, caller);

    // The first turns of one local owner's step, or of a group of steps several owners commit together (#6350), which
    // can start more than one publication.
    internal ValueTask<bool> ProtectInlineCommitAsync(IReadOnlyList<PendingRootStart> starts,
        Func<SharedStoreTransaction, CancellationToken, ValueTask<bool>> write, Func<bool> canCommit, CancellationToken token) =>
        starts.Count > 0 && starts.Any(start => start.Type != starts[0].Type || start.TypeData != starts[0].TypeData)
            ? ProtectPublicationsAsync(starts, write, canCommit, token)
            : ProtectAndCommitAsync(starts, write, canCommit, token, token);

    // The starts of several publications in one transaction, under the open protection row of each. A write conflict is
    // retried in a new transaction within the budget, and each attempt calls the write again. False (a publication that no longer matches, a
    // row that is not open, a refused write) commits nothing.
    // A group then commits its steps on their own, and a refused step of several publications tries again with one step
    // per publication (EfStore.RootWorker.cs), where each takes the single-publication path above with its own retries.
    private async ValueTask<bool> ProtectPublicationsAsync(IReadOnlyList<PendingRootStart> starts,
        Func<SharedStoreTransaction, CancellationToken, ValueTask<bool>> write, Func<bool> canCommit, CancellationToken token)
    {
        if (scope.Value != actors.Tenant) return false;
        var publications = new List<(IReadOnlyCollection<RuntimeKernelExecutablePin> Pins, AtomicPublishedExecutableAuthority Authority)>();
        foreach (var group in starts.GroupBy(start => (start.Type, start.TypeData)))
        {
            if (group.Any(start => start.Tenant != actors.Tenant) ||
                KernelExecutableSelection.Read(group.Key.Type, group.Key.TypeData) is not
                    { Executable: { } exact, PublishedStart: { } publication } selected ||
                publication is not { SourceReferenceId.Length: > 0, SlotName.Length: > 0, ActivationId.Length: > 0, SlotRevision: > 0 } ||
                publication.SubjectId is not null && string.IsNullOrWhiteSpace(publication.SubjectId))
                return false;
            publications.Add(([.. group.Select(start => new RuntimeKernelExecutablePin(scope, actors.Tenant, start.Actor.Id, exact, start.Issuance))],
                new(selected.Definition, publication.SlotName, publication.SourceReferenceId,
                    (slot, source) => MatchesPublishedSlot(publication, slot) && MatchesPublishedSource(selected, publication, source))));
        }
        using var bounded = Limit(token);
        await using var runtime = await scopes.CreateAsyncScopeAsync(scope);
        var services = runtime.ServiceProvider;
        if (services.GetRequiredService<IRuntimeKernelExecutablePinStore>() is not IAtomicPublishedExecutablePins store ||
            !store.HasPhysicalPublicationAuthority(services.GetRequiredService<IWorkflowActivationAuthority>(),
                services.GetRequiredService<IWorkflowExecutableSourceReferenceStore>()))
            return false;
        try { return await store.TryAdmitProtectedAsync(publications, Joined(write), canCommit, bounded.Token, token); }
        catch (Exception error) when (error is WorkflowExecutableDependencyGraphException or InvalidDataException)
        {
            // Raised before COMMIT, as on the single-publication path: the selection or a protection row is refused.
            logger.LogWarning(error, "Atomic executable protection refused a publication of a group for tenant {Tenant}.", actors.Tenant);
            return false;
        }
    }

    private async ValueTask<bool> ProtectAndCommitAsync(IReadOnlyList<PendingRootStart> starts,
        Func<SharedStoreTransaction, CancellationToken, ValueTask<bool>> write, Func<bool>? canCommit, CancellationToken token, CancellationToken caller)
    {
        if (starts.Count == 0 || scope.Value != actors.Tenant ||
            KernelExecutableSelection.Read(starts[0].Type, starts[0].TypeData) is not { Executable: { } exact, PublishedStart: not null } selected ||
            starts.Any(start => start.Tenant != actors.Tenant || start.Type != starts[0].Type || start.TypeData != starts[0].TypeData))
            return false;
        var pins = starts.Select(start => new RuntimeKernelExecutablePin(scope, actors.Tenant, start.Actor.Id, exact, start.Issuance)).ToArray();
        var shared = new SharedAdmission(write, canCommit, caller);
        // A storage failure can follow a COMMIT that landed, when the store could not read its pins back either.
        // Only a later attempt that finds the pins settles it, with true. Until then the outcome is unknown: running
        // out of budget, or a later refusal (the publication may have changed since), must not be reported as a
        // refusal the client would retry as a new start. The price is that a storage failure before any COMMIT is
        // also reported as an error and not as "busy" when no later attempt succeeds within the budget.
        Exception? unsettled = null;
        while (true)
        {
            RequireBudget();
            bool accepted;
            try { accepted = await TryPinAsync(pins, token, selected, shared); }
            catch (Exception error) when (error is WorkflowExecutableDependencyGraphException or InvalidDataException)
            {
                logger.LogWarning(error, "Atomic executable protection refused the selected identity for tenant {Tenant}.", actors.Tenant);
                if (unsettled is not null) throw Unknown();
                return false;
            }
            catch (Exception error) when (error is WorkflowExecutableRootWriteLeaseLostException or WorkflowExecutableRootWriteLeaseUnavailableException ||
                IsTransientHeldStorageFailure(error))
            {
                // Lease failures and a budget that ran out happen before COMMIT, which observes the caller's token.
                if (error is not (WorkflowExecutableRootWriteLeaseLostException or WorkflowExecutableRootWriteLeaseUnavailableException) &&
                    !(error is OperationCanceledException && token.IsCancellationRequested && !caller.IsCancellationRequested))
                    unsettled ??= error;
                RequireBudget();
                try { await Task.Delay(HeldRetryDelay, clock, token); }
                catch (OperationCanceledException) { RequireBudget(); throw; }
                continue;
            }
            if (accepted || unsettled is null) return accepted;
            throw Unknown();
        }

        void RequireBudget()
        {
            if (!token.IsCancellationRequested) return;
            if (unsettled is not null && !caller.IsCancellationRequested) throw Unknown();
            token.ThrowIfCancellationRequested();
        }

        TimeoutException Unknown() => new(
            "The outcome of the atomic start admission is unknown: storage failed and the pins could not be read back.", unsettled);
    }

    private static bool IsTransientHeldStorageFailure(Exception error)
    {
        // A Runtime store or a provider execution strategy can wrap the original failure. SQLite reports busy and locked by code.
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is InvalidDataException) return false;
            if (cause is OperationCanceledException or TimeoutException or DbException { IsTransient: true } or
                SqliteException { SqliteErrorCode: 5 or 6 })
                return true;
        }
        return false;
    }

    internal ValueTask<bool> ProtectEventStartAsync(PendingRootStart start, EventStartTarget target, CancellationToken token)
    {
        var authority = target.Registration;
        if (start.Tenant != actors.Tenant || target.Tenant != actors.Tenant || scope.Value != actors.Tenant ||
            start.Type != authority.Template.Type || start.TypeData != authority.Template.TypeData ||
            KernelExecutableSelection.Read(start.Type, start.TypeData) is not
                { Executable: { } exact, PublishedStart: { } publication } ||
            exact.ArtifactId != authority.ArtifactId || publication.ActivationId != authority.ActivationId ||
            publication.SourceReferenceId != authority.SourceReferenceId || publication.SlotId != target.Slot ||
            publication.SlotRevision != target.Revision)
            return ValueTask.FromResult(false);

        // The accepted provider target already chose this immutable publication before replacement.
        // The tentative pin is still created under the ordinary material root write fence.
        return TryPinAsync([new(scope, actors.Tenant, start.Actor.Id, exact, start.Issuance)], token);
    }

    private async ValueTask<bool> TryPinAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, CancellationToken token,
        KernelExecutableSelection? selected = null, SharedAdmission? shared = null)
    {
        using var bounded = Limit(token);
        await using var runtime = await scopes.CreateAsyncScopeAsync(scope);
        var services = runtime.ServiceProvider;
        var store = services.GetRequiredService<IRuntimeKernelExecutablePinStore>();
        if (selected?.TestStart is { } test)
        {
            if (test.RootActor is not null || await ReadTestRunAuthorityAsync(services, test, bounded.Token) is not { } authority ||
                authority.Source.ArtifactId != selected.Workflow || authority.Source.DefinitionId != selected.Definition)
                return false;
            var current = authority.Current;

            var pin = pins.Single();
            var selectedBinding = new WorkflowTestRunActorBinding(pin.ActorReference, pin.Issuance);
            if (current.IsolatedActor is { } previous && previous != selectedBinding)
            {
                // Query the issuing store before beginning the Runtime transaction. Disarm is permanent.
                if (testActors is null || await foundation.ConfirmPreparedStartAsync(testActors,
                    new(previous.ActorReference), previous.Issuance, bounded.Token) != RootStartProof.PreparationDisarmed)
                    return false;
            }

            return await store.TryPinTestRunAsync(pin, current.Scope, authority.Source, current.IsolatedActor, bounded.Token);
        }
        if (selected?.PublishedStart is not { } publication) return await store.TryPinAsync(pins, bounded.Token);

        // The preparation fingerprints the complete start header. The Runtime transaction fences the
        // exact current rows before it makes the pin and its GC root visible.
        if (publication is not { SourceReferenceId.Length: > 0, SlotName.Length: > 0, ActivationId.Length: > 0, SlotRevision: > 0 } ||
            publication.SubjectId is not null && string.IsNullOrWhiteSpace(publication.SubjectId)) return false;
        var sources = services.GetRequiredService<IWorkflowExecutableSourceReferenceStore>();
        var slots = services.GetRequiredService<IWorkflowActivationAuthority>();
        if (shared is { } atomic && ((IAtomicPublishedExecutablePins)store).HasPhysicalPublicationAuthority(slots, sources))
            return await ((IAtomicPublishedExecutablePins)store).TryPinAndAdmitAsync(pins,
                new(selected.Definition, publication.SlotName, publication.SourceReferenceId,
                    (slot, source) => MatchesSlot(slot) && MatchesSource(source)),
                Joined(atomic.Write), atomic.CanCommit, bounded.Token, atomic.Caller);

        var source = await sources.FindAsync(publication.SourceReferenceId, bounded.Token);
        if (source is null || !MatchesSource(source)) return false;
        var slot = await slots.FindAsync(selected.Definition, publication.SlotName, bounded.Token);
        if (slot is null || !MatchesSlot(slot)) return false;
        if (shared is { } observed)
            return await ((IAtomicPublishedExecutablePins)store).TryPinAndAdmitAsync(pins, slot, source,
                Joined(observed.Write), observed.CanCommit, bounded.Token, observed.Caller);
        return await store.TryPinPublishedAsync(pins.Single(), slot, source, bounded.Token);

        bool MatchesSource(WorkflowExecutableSourceReference source) => MatchesPublishedSource(selected, publication, source);

        bool MatchesSlot(WorkflowActivationSlot slot) => MatchesPublishedSlot(publication, slot);
    }

    // Hands the Runtime store's open transaction to the actor store. Neither side's transaction type is known here.
    private static Func<RuntimeStoreTransaction, CancellationToken, ValueTask<bool>> Joined(Func<SharedStoreTransaction, CancellationToken, ValueTask<bool>> write) =>
        (transaction, token) => write(new(transaction.ProviderTransaction), token);

    private bool MatchesPublishedSource(KernelExecutableSelection selected, WorkflowPublishedStart publication, WorkflowExecutableSourceReference source) =>
            source.ArtifactId == selected.Workflow && source.DefinitionId == selected.Definition &&
            source.Scope == WorkflowExecutableReferenceScope.Published && source.ActivationId == publication.ActivationId &&
            source.SourceKind == publication.SourceKind && source.SourceId == publication.SourceId && source.SourceVersion == publication.SourceVersion &&
            source.DefinitionVersionId == publication.DefinitionVersionId && source.ArtifactVersion == publication.ArtifactVersion &&
            source.SlotId == publication.SlotId && (source.TenantId ?? PersistenceScope.DefaultValue) == actors.Tenant &&
            (source.PublicationScope is null || source.PublicationScope == scope) && source.IsLive(clock.GetUtcNow()) &&
            KernelSourceStamp.Digest(source) == publication.SourceDigest;

    private static bool MatchesPublishedSlot(WorkflowPublishedStart publication, WorkflowActivationSlot slot) =>
        slot.SlotId == publication.SlotId && slot.ActiveActivationId == publication.ActivationId && slot.Revision == publication.SlotRevision;

    private async ValueTask<(WorkflowTestScopeRecord Current, WorkflowExecutableSourceReference Source)?> ReadTestRunAuthorityAsync(
        IServiceProvider services, WorkflowTestStart test, CancellationToken token)
    {
        if (test is not { ScopeId.Length: > 0, Partition.Length: > 0, SourceDigest.Length: > 0 } ||
            (test.Tenant ?? PersistenceScope.DefaultValue) != scope.Value || test.ExpiresAt <= clock.GetUtcNow() ||
            test.ScopeId != test.SourceReferenceId || test.SubjectId is not null && string.IsNullOrWhiteSpace(test.SubjectId))
            return null;
        var source = await services.GetRequiredService<IWorkflowExecutableSourceReferenceStore>().FindAsync(test.SourceReferenceId, token);
        if (source is null || source.Scope != WorkflowExecutableReferenceScope.TestRun || source.TenantId != test.Tenant ||
            source.ExpiresAt != test.ExpiresAt || source.SourceKind != test.SourceKind || source.SourceId != test.SourceId ||
            source.SourceVersion != test.SourceVersion || source.DefinitionVersionId != test.DefinitionVersionId ||
            source.ArtifactVersion != test.ArtifactVersion || !source.IsLive(clock.GetUtcNow()) ||
            KernelSourceStamp.Digest(source) != test.SourceDigest)
            return null;
        var expected = new WorkflowTestScope(test.ScopeId, test.ExpiresAt, test.Tenant, new(test.Partition));
        var current = await services.GetRequiredService<IWorkflowTestScopeStore>().FindAsync(test.ScopeId, token);
        return current is { State: WorkflowTestScopeState.Open } && WorkflowTestScope.ContextEquals(current.Scope, expected)
            ? (current, source) : null;
    }

    internal async Task RunAsync(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(CleanupCadence, clock);
            do
            {
                if (foundation.TakesPreparedStarts) await PrunePreparedStartsAsync(token);
                // Before the pin page: a pass with no open pins ends the iteration early.
                await ReleaseProtectionsAsync(token);
                try
                {
                    using var pageBudget = Limit(token);
                    await using var runtime = await scopes.CreateAsyncScopeAsync(scope);
                    var store = runtime.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinStore>();
                    var scan = runtime.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinScanStore>();
                    var page = await scan.ReadScanPageAsync(scope, PageSize, pageBudget.Token);
                    if (page is null) continue;
                    foreach (var pin in page.Items)
                    {
                        token.ThrowIfCancellationRequested();
                        if (pin.Scope != scope || pin.Tenant != actors.Tenant) continue;
                        await ReleaseAsync(store, pin, token);
                    }
                    using var checkpointBudget = Limit(token);
                    await scan.TryAdvanceScanAsync(scope, page, checkpointBudget.Token);
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    logger.LogWarning(error, "Executable pin cleanup will retry for tenant {Tenant}.", actors.Tenant);
                }
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogError(error, "Executable pin cleanup stopped for tenant {Tenant}.", actors.Tenant);
        }
    }

    /// <summary>
    /// Releases superseded executable protection rows (#6350) once nothing can still need their executable: the row
    /// was superseded at least <see cref="ReleaseGrace"/> ago, and the Foundation answers a definite "no" to whether a
    /// root that is not retired, or a preparation, carries the executable label. Any other answer waits for a later pass.
    /// A row an activation reopened in between keeps its new revision and is not released.
    /// </summary>
    internal async Task ReleaseProtectionsAsync(CancellationToken token, bool sweepNow = false)
    {
        if (_presenceUnavailable || _releaseCursor is null && !sweepNow && clock.GetUtcNow() < _nextReleaseSweep ||
            _presence is null && clock.GetUtcNow() < _presenceRetryAt) return;
        try
        {
            using var bounded = Limit(token);
            await using var runtime = await scopes.CreateAsyncScopeAsync(scope);
            if (runtime.ServiceProvider.GetService<IRuntimeKernelExecutableProtectionStore>() is not { } protections) return;
            var (candidates, next) = await protections.ListReleasableAsync(scope, clock.GetUtcNow() - ReleaseGrace, _releaseCursor,
                PageSize, bounded.Token);
            if (next is null) _nextReleaseSweep = clock.GetUtcNow() + ReleaseSweepCadence;
            if (candidates.Count > 0 && Presence() is null && !_presenceUnavailable) return; // Keep the cursor for the retry.
            if (_presence is { } presence)
                foreach (var (artifactId, revision) in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (await presence.HasLiveExecutableAsync(artifactId, bounded.Token) != false) continue;
                        if (await protections.TryReleaseAsync(scope, artifactId, revision, clock.GetUtcNow(), bounded.Token))
                            logger.LogDebug("Released the protection of executable {Artifact} for tenant {Tenant}.", artifactId, actors.Tenant);
                    }
                    catch (Exception error) when (!token.IsCancellationRequested && error is not OperationCanceledException)
                    {
                        // The row waits for the next sweep and holds back no later row.
                        logger.LogWarning(error, "The protection of executable {Artifact} stays for tenant {Tenant}.", artifactId, actors.Tenant);
                    }
                }
            _releaseCursor = next;
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            logger.LogWarning(error, "Executable protection release will retry for tenant {Tenant}.", actors.Tenant);
        }

        IPreparedRootStartHandoff? Presence()
        {
            if (_presence is not null) return _presence;
            if (clock.GetUtcNow() < _presenceRetryAt) return null;
            try { return _presence = foundation.BindPreparedStartQualification(actors); }
            catch (InvalidOperationException error)
            {
                // A store that is not installed yet, or a profile without protected root starts: try again later.
                _presenceRetryAt = clock.GetUtcNow() + TimeSpan.FromMinutes(1);
                logger.LogDebug(error, "Executable protections wait for the Foundation presence read for tenant {Tenant}.", actors.Tenant);
                return null;
            }
            catch (NotSupportedException error)
            {
                // Without the presence read nothing proves a release; the rows stay retention roots.
                _presenceUnavailable = true;
                logger.LogInformation(error, "Executable protections are not released for tenant {Tenant}: the Foundation store cannot read live executables.", actors.Tenant);
                return null;
            }
        }
    }

    private async Task PrunePreparedStartsAsync(CancellationToken token)
    {
        try
        {
            using var bounded = Limit(token);
            await foundation.PrunePreparedStartsAsync(actors, bounded.Token);
            if (testActors is not null)
                await foundation.PrunePreparedStartsAsync(testActors, bounded.Token);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            logger.LogWarning(error, "Prepared root cleanup will retry for tenant {Tenant}.", actors.Tenant);
        }
    }

    private async Task ReleaseAsync(IRuntimeKernelExecutablePinStore store, RuntimeKernelExecutablePin pin, CancellationToken token)
    {
        try
        {
            using var bounded = Limit(token);
            _ = await store.TryReleaseAsync(pin, ConfirmAsync, bounded.Token);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            logger.LogWarning(error, "Proof of actor birth {Actor} is unavailable for tenant {Tenant}.", pin.ActorReference, actors.Tenant);
        }

        async ValueTask<RuntimeKernelExecutablePinProof> ConfirmAsync(RuntimeKernelExecutablePin exact, CancellationToken cancellationToken)
        {
            if (exact != pin) return RuntimeKernelExecutablePinProof.Unresolved;
            if (PendingRootStart.OwnsIssuance(exact.Issuance))
            {
                var selectedTenant = exact.IsolatedTenant is null ? actors : testActors;
                if (!foundation.TakesPreparedStarts || selectedTenant is null ||
                    exact.IsolatedTenant is { } isolated && isolated != selectedTenant.Tenant)
                    return RuntimeKernelExecutablePinProof.Unresolved;
                var root = await foundation.ConfirmPreparedStartAsync(selectedTenant, new(exact.ActorReference), exact.Issuance, cancellationToken);
                return root switch
                {
                    RootStartProof.BirthRetired => RuntimeKernelExecutablePinProof.BirthRetired,
                    RootStartProof.PreparationDisarmed => RuntimeKernelExecutablePinProof.IssuanceFencedAbsent,
                    _ => RuntimeKernelExecutablePinProof.Unresolved
                };
            }

            var childTenant = exact.IsolatedTenant is null ? actors : testActors;
            if (childTenant is null || exact.IsolatedTenant is { } childIsolated &&
                (!foundation.TakesAttachedTestRuns || childTenant.Tenant != childIsolated))
                return RuntimeKernelExecutablePinProof.Unresolved;
            var proof = await foundation.ConfirmChildBirthAsync(childTenant, new(exact.ActorReference), exact.Issuance, cancellationToken);
            return proof switch
            {
                FoundationChildBirthProof.BirthRetired => RuntimeKernelExecutablePinProof.BirthRetired,
                FoundationChildBirthProof.IssuanceFencedAbsent => RuntimeKernelExecutablePinProof.IssuanceFencedAbsent,
                _ => RuntimeKernelExecutablePinProof.Unresolved
            };
        }
    }

    private static CancellationTokenSource Limit(CancellationToken token)
    {
        var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
        bounded.CancelAfter(OperationBudget);
        return bounded;
    }
}
