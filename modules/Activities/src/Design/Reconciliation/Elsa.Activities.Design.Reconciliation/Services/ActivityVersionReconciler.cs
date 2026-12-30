using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Services;
using Elsa.Activities.Design.Persistence.Core.Contracts;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Filters;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Reconciliation.Options;
using Elsa.Events.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Primitives.Contracts;
using Elsa.Primitives.Enums;
using Elsa.Primitives.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Activities.Design.Reconciliation.Services;

/// <summary>
/// Model X reconciliation policy (provisional, pending architecture review). For each candidate version contributed by source modules:
///
/// 1. Find the parent definition by its surrogate Id or by the natural key
///    <c>(SourceKind, SourceId, ActivityTypeKey)</c>.
/// 2. If no parent exists, persist a fresh Definition + Version with immutable provenance.
///    The version carries a hash of its contract.
///    A parent that is edited in Studio on this host takes no version from a source: the candidate is refused and recorded.
/// 3. If the parent exists but the specific Version number does not, append the Version
///    with immutable provenance and its hash.
/// 4. If <c>(DefinitionId, Version)</c> is already persisted, compare the hashes, which cover the contract:
///    - Hashes differ → <see cref="ActivityVersionHashMismatchException"/> (the source is broken — same logical
///      identity, different contract).
///    - Hashes match, but the labels, hints or options differ → store the incoming ones, unless they come from an older
///      build. During a rolling upgrade, and after a rollback, the catalog keeps the wording of the newest build.
///    - Otherwise → honor <see cref="DuplicateHandling"/>.
///
/// A version is stored with the activity versions this host has installed (<see cref="ActivityPins"/>), and with the hash
/// of the contract as its source wrote it, so an unchanged source stays unchanged when a host is upgraded.
///
/// No per-pass mutating state is carried by any entity in this domain. Source disappearance
/// is intentionally not tracked. Versions are never deleted.
///
/// Reads are batched (issue #417 item 1): the definitions and versions the whole candidate set could
/// touch are prefetched once, then the per-candidate lookups run against in-memory indexes that are
/// updated on every create/append. This is byte-for-byte result-equivalent to a per-candidate re-read
/// — including two candidates that target the same not-yet-persisted definition, where the first
/// creates it and the second must observe it — because the indexes mirror post-write state exactly.
/// All throws (identity-collision, hash-mismatch) still fire lazily inside the ordered candidate loop
/// at the same candidate they did before batching; the prefetch is read-only and never throws.
/// </summary>
public sealed class ActivityVersionReconciler(
    ILogger<ActivityVersionReconciler> logger,
    IInlineEventPublisher eventPublisher,
    IOptions<ActivityVersionReconcilerOptions> options,
    IActivityDefinitionStore definitionStore,
    IActivityDefinitionVersionStore versionStore,
    IActivityDefinitionAuthoringStore authoringStore,
    IAddActivityDefinitionCommand addNewDefinitionCommand,
    IAddActivityDefinitionVersionCommand addVersionCommand,
    IRefreshActivityDefinitionVersionCommand refreshVersionCommand,
    IActivityDefinitionHasher hasher,
    IEnumerable<IActivitySourceVersionPublisher>? sourceVersionPublishers = null,
    IActivityReconciliationDiagnosticStore? diagnosticStore = null,
    IActivityRegistry? activityRegistry = null
)
    : IActivityVersionReconciler
{
    public async Task Reconcile(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Handlers contribute by adding to the event's directly-accessible Versions collection;
        // the reconciler reads the accumulated set after dispatch.
        var @event = new ActivityVersionsReconciling();
        await eventPublisher.Publish(@event, cancellationToken);

        var (definitionIndex, versionIndex) = await Prefetch(@event.Versions, cancellationToken);

        var pass = new SourcePublicationPass(await FindStudioOwnedDefinitionsAsync(definitionIndex.Ids, cancellationToken));
        try
        {
            foreach (var version in @event.Versions)
            {
                await ReconcileVersion(version, definitionIndex, versionIndex, pass, cancellationToken);
            }

            if (SingleSourceVersionPublisher() is { } sourceVersionPublisher)
                await RetryRefusedPublicationsAsync(sourceVersionPublisher, pass, cancellationToken);

            await CompareAddedVersionsAsync(pass.Added, cancellationToken);
        }
        finally
        {
            // A pass that ends early, on a hash mismatch for example, still reports what it refused up to that point.
            foreach (var refusal in pass.Refusals.Values)
                RecordRefusal(refusal);
        }

        if (SingleSourceVersionPublisher() is null)
            return;

        // A complete pass is the whole truth about refusals: an entry for a version this pass did not refuse (published,
        // or no longer contributed, such as one a source replaced by a fixed next version) is no longer current.
        if (diagnosticStore is not null)
            foreach (var versionId in diagnosticStore.List().Keys.Where(id => !pass.Refusals.ContainsKey(id)))
                diagnosticStore.Clear(versionId);
    }

    /// <summary>
    /// Publishes again, in rounds, the source-owned versions this pass refused, in the order they were first tried, for as
    /// long as a round publishes at least one of them. A version that uses another version contributed later in the pass,
    /// or by a source that contributes after its own, is refused until that dependency is published; the next round then
    /// publishes it. Only the publication is retried: the candidate's other reconciliation steps ran once, in the first
    /// round. Versions that use each other never publish, so a round that publishes none of them ends the pass.
    /// </summary>
    private async Task RetryRefusedPublicationsAsync(
        IActivitySourceVersionPublisher publisher,
        SourcePublicationPass pass,
        CancellationToken cancellationToken)
    {
        var pending = pass.Retries.ToList();
        while (pending.Count > 0)
        {
            var stillRefused = new List<PendingSourcePublication>();
            foreach (var publication in pending)
                if (!await TryPublishSourceVersionAsync(publisher, pass, publication, cancellationToken))
                    stillRefused.Add(publication);
            if (stillRefused.Count == pending.Count)
                return;
            pending = stillRefused;
        }
    }

    /// <summary>
    /// Read-only prefetch of every definition and version the candidate set could touch, seeding the
    /// two mutable in-loop indexes. Batches read #2 as the union of an <c>Id IN</c> read and an
    /// <c>ActivityTypeKey IN</c> read (identical result set to the per-candidate <c>Id OR key</c>
    /// lookup, deduped by Id) and read #3 as a single <c>DefinitionId IN</c> read. Never throws — all
    /// identity/hash validation stays in the ordered candidate loop so throw ordering is preserved.
    /// </summary>
    private async Task<(DefinitionIndex, VersionIndex)> Prefetch(
        ICollection<IActivityDefinitionVersion> candidates,
        CancellationToken cancellationToken)
    {
        var ids = candidates.Select(v => v.Definition.Id).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToArray();
        var keys = candidates.Select(v => v.Definition.ActivityTypeKey).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToArray();

        var definitionIndex = new DefinitionIndex();

        if (ids.Length > 0)
            definitionIndex.SeedRange(await definitionStore.ListAsync(new ActivityDefinitionFilter { Ids = ids }, cancellationToken));
        if (keys.Length > 0)
            definitionIndex.SeedRange(await definitionStore.ListAsync(new ActivityDefinitionFilter { ActivityTypeKeys = keys }, cancellationToken));

        var versionIndex = new VersionIndex();
        var knownDefinitionIds = definitionIndex.Ids.ToArray();

        if (knownDefinitionIds.Length > 0)
            versionIndex.SeedRange(await versionStore.ListByDefinitionIdsAsync(knownDefinitionIds, cancellationToken));

        return (definitionIndex, versionIndex);
    }

    private async Task<HashSet<string>> FindStudioOwnedDefinitionsAsync(IEnumerable<string> definitionIds, CancellationToken cancellationToken)
    {
        var ids = definitionIds.ToArray();
        if (ids.Length == 0)
            return [];
        var states = await authoringStore.ListAsync(ids, cancellationToken);
        return states.Where(state => state.ContentAuthority.Kind == ActivityContentAuthorityKind.Design).Select(state => state.DefinitionId).ToHashSet(StringComparer.Ordinal);
    }

    private async Task ReconcileVersion(
        IActivityDefinitionVersion incomingVersion,
        DefinitionIndex definitionIndex,
        VersionIndex versionIndex,
        SourcePublicationPass pass,
        CancellationToken cancellationToken)
    {
        var sourceVersionPublisher = SingleSourceVersionPublisher();
        var installedPayload = PayloadWithInstalledVersions(incomingVersion);

        var definition = definitionIndex.Find(
            incomingVersion.Definition.Id,
            incomingVersion.Definition.ActivityTypeKey
        );

        if (definition is null)
        {
            // Fresh definition + first version (the candidate's own DefinitionId is kept).
            var newDefinition = ActivityDefinition.From(incomingVersion.Definition);
            var newVersion = ActivityDefinitionVersion.From(incomingVersion);
            newVersion.Definition = newDefinition;
            newVersion.DescriptorPayload = installedPayload;
            pass.Added.Add(newVersion);
            if (sourceVersionPublisher is null)
                await addNewDefinitionCommand.Execute(
                    CreateOperationKey("create", incomingVersion),
                    newDefinition,
                    newVersion,
                    cancellationToken);
            else if (!await PublishSourceVersionAsync(sourceVersionPublisher, pass, newDefinition, newVersion, cancellationToken))
                return;

            // Mirror the write into the indexes so a later candidate targeting the same definition
            // observes it exactly as a per-candidate re-read would (the same-new-definition-twice case).
            definitionIndex.Add(newDefinition);
            versionIndex.Add(newVersion);
            return;
        }

        if (pass.StudioOwnedDefinitions.Contains(definition.Id))
        {
            pass.Refusals[incomingVersion.Id] = new(definition, ActivityDefinitionVersion.From(incomingVersion, definition.Id), [new(
                "activity.source.owned-by-studio",
                ActivityDiagnosticSeverity.Error,
                $"'{definition.ActivityTypeKey}' is edited in Studio on this host, so version {incomingVersion.Version} from source '{incomingVersion.SourceId}' is not imported. The host keeps its own versions.",
                new("ActivitySourceVersion", incomingVersion.Id, definition.Id, Revision: 0),
                Remediation: "Change and publish the activity in Studio, or remove it from the source.")]);
            return;
        }

        // Definition exists. Lookup the specific version by (DefinitionId, Version) — build-metadata-
        // insensitive by matching on the normalised sort key, so 1.0.0 and 1.0.0+build are
        // the same logical version.
        var incomingSortKey = SemVer.ToSortKey(incomingVersion.Version);
        var existingVersion = versionIndex.Find(definition.Id, incomingSortKey);

        if (existingVersion is null)
        {
            // Definition exists but this Version number doesn't. Append, rebinding the version to the
            // existing definition's id while keeping the candidate's hash unchanged.
            var appended = ActivityDefinitionVersion.From(incomingVersion, definition.Id);
            appended.Definition = definition;
            appended.DescriptorPayload = installedPayload;
            pass.Added.Add(appended);
            if (sourceVersionPublisher is null)
                await addVersionCommand.Execute(
                    CreateOperationKey("append", incomingVersion),
                    appended,
                    cancellationToken);
            else if (!await PublishSourceVersionAsync(sourceVersionPublisher, pass, definition, appended, cancellationToken))
                return;
            versionIndex.Add(appended);
            return;
        }

        // (DefinitionId, Version) is already persisted — Model X duplicate path.
        if (!await CompareWithStoredAsync(definition, existingVersion, incomingVersion, cancellationToken))
            HandleHashMatchedDuplicate(definition, incomingVersion.Version);
        if (sourceVersionPublisher is not null)
        {
            existingVersion.Definition ??= definition;
            await PublishSourceVersionAsync(sourceVersionPublisher, pass, definition, existingVersion, cancellationToken);
        }
    }

    private JsonElement PayloadWithInstalledVersions(IActivityDefinitionVersion version)
    {
        var resolution = ActivityPins.MoveToInstalled(version.DescriptorPayload, activityRegistry);
        foreach (var pin in resolution.Unresolved)
            logger.LogWarning(
                "Activity '{ActivityTypeKey}' v{Version} uses '{PinnedActivityTypeKey}' {PinnedVersion}, which this host cannot run; it has {InstalledVersions}.",
                version.Definition.ActivityTypeKey, version.Version, pin.ActivityTypeKey, pin.Version, string.Join(", ", pin.InstalledVersions));
        return resolution.Json;
    }

    /// <summary>
    /// Another host can add the same version at the same moment, and then its row is the one that is stored. So what this pass
    /// added is compared with what is stored, like a version that a source lists again.
    /// </summary>
    private async Task CompareAddedVersionsAsync(IReadOnlyCollection<ActivityDefinitionVersion> added, CancellationToken cancellationToken)
    {
        if (added.Count == 0)
            return;
        var stored = new VersionIndex();
        stored.SeedRange(await versionStore.ListByDefinitionIdsAsync(added.Select(version => version.DefinitionId).Distinct().ToArray(), cancellationToken));
        foreach (var version in added)
            // A version whose publication was refused isn't stored.
            if (stored.Find(version.DefinitionId, version.SemVerSortKey) is { } storedVersion)
                await CompareWithStoredAsync(version.Definition!, storedVersion, version, cancellationToken);
    }

    /// <summary>
    /// Refuses another contract, and stores the incoming presentation unless it is the stored one or comes from an older build.
    /// Says whether it stored anything.
    /// </summary>
    private async Task<bool> CompareWithStoredAsync(
        ActivityDefinition definition,
        ActivityDefinitionVersion storedVersion,
        IActivityDefinitionVersion incomingVersion,
        CancellationToken cancellationToken)
    {
        if (!HaveSameContract(definition, storedVersion, incomingVersion))
            throw new ActivityVersionHashMismatchException(
                definitionId: definition.Id,
                activityTypeKey: definition.ActivityTypeKey,
                persistedVersion: storedVersion.Version,
                incomingVersion: incomingVersion.Version,
                persistedHash: storedVersion.Hash,
                incomingHash: incomingVersion.Hash ?? string.Empty);

        // A host that starts at the same time can write first. Its build then decides again who is the newest.
        while (ActivityVersionPresentation.Replaces(incomingVersion, storedVersion))
            if (await refreshVersionCommand.ExecuteAsync(storedVersion, incomingVersion, cancellationToken))
                return true;
        return false;
    }

    /// <summary>
    /// A reusable activity from a file can name another version of an activity it uses, for example after an export from an
    /// upgraded host. That is the same contract when this host moves both to the same version and the stored one is new enough.
    /// </summary>
    private bool HaveSameContract(ActivityDefinition definition, ActivityDefinitionVersion stored, IActivityDefinitionVersion incoming) =>
        stored.Hash == incoming.Hash ||
        HashWithInstalledVersions(definition, stored) == HashWithInstalledVersions(definition, incoming) &&
        ActivityPins.AreMetBy(incoming.DescriptorPayload, stored.DescriptorPayload);

    private string HashWithInstalledVersions(ActivityDefinition definition, IActivityDefinitionVersion version)
    {
        var moved = ActivityDefinitionVersion.From(version);
        moved.DescriptorPayload = ActivityPins.MoveToInstalled(version.DescriptorPayload, activityRegistry).Json;
        return hasher.Hash(definition, moved);
    }

    /// <summary>
    /// Publishes one source-owned version and says whether it was published. A refused version is held for the pass's
    /// retry rounds, once per version; nothing of it was written, so the caller skips it and the pass goes on.
    /// </summary>
    private async Task<bool> PublishSourceVersionAsync(
        IActivitySourceVersionPublisher publisher,
        SourcePublicationPass pass,
        ActivityDefinition definition,
        ActivityDefinitionVersion version,
        CancellationToken cancellationToken)
    {
        var publication = new PendingSourcePublication(definition, version);
        if (await TryPublishSourceVersionAsync(publisher, pass, publication, cancellationToken))
            return true;
        // A version a source contributes twice is retried once.
        if (!pass.Retries.Any(x => StringComparer.Ordinal.Equals(x.Version.Id, version.Id)))
            pass.Retries.Add(publication);
        return false;
    }

    /// <summary>
    /// Publishes a source-owned version once. A version that publishes clears what this or an earlier pass recorded for it;
    /// a refused one keeps its latest diagnostics, recorded when the pass ends.
    /// </summary>
    private async Task<bool> TryPublishSourceVersionAsync(
        IActivitySourceVersionPublisher publisher,
        SourcePublicationPass pass,
        PendingSourcePublication publication,
        CancellationToken cancellationToken)
    {
        var (definition, version) = publication;
        var result = await publisher.PublishAsync(definition, version, cancellationToken);
        if (result.IsPublished)
        {
            pass.Refusals.Remove(version.Id);
            diagnosticStore?.Clear(version.Id);
            return true;
        }

        // A bridge may refuse without an error saying why; the refusal still names itself, so it is logged and recorded.
        IReadOnlyList<ActivityDiagnostic> diagnostics = result.Diagnostics.Any(x => x.Severity == ActivityDiagnosticSeverity.Error)
            ? result.Diagnostics
            : ActivityDiagnosticOrderer.Order([.. result.Diagnostics, new(
                "activity.source.publication-refused",
                ActivityDiagnosticSeverity.Error,
                "The publishing bridge refused the source-owned version without a stated reason.",
                new("ActivitySourceVersion", version.Id, definition.Id, Revision: 0),
                Remediation: "Check the node log for the publishing bridge, correct the source content and reconcile again.")]);
        pass.Refusals[version.Id] = new(definition, version, diagnostics);
        return false;
    }

    /// <summary>Logs a version the pass ended without publishing, with each of its diagnostics, and records it.</summary>
    private void RecordRefusal(SourceRefusal refusal)
    {
        var (definition, version, diagnostics) = refusal;
        diagnosticStore?.Record(version.Id, diagnostics);
        if (logger.IsEnabled(LogLevel.Warning))
            foreach (var diagnostic in diagnostics)
                logger.LogWarning(
                    "Source-owned activity version '{DefinitionVersionId}' ({ActivityTypeKey} {Version}) was not published: {DiagnosticCode}: {DiagnosticMessage}",
                    version.Id,
                    definition.ActivityTypeKey,
                    version.Version,
                    diagnostic.Code,
                    diagnostic.Message);
    }

    /// <summary>The source-owned publications of one pass: those refused so far, to retry, and each refused version's latest refusal.</summary>
    private sealed class SourcePublicationPass(IReadOnlySet<string> studioOwnedDefinitions)
    {
        public IReadOnlySet<string> StudioOwnedDefinitions { get; } = studioOwnedDefinitions;
        public List<ActivityDefinitionVersion> Added { get; } = [];
        public List<PendingSourcePublication> Retries { get; } = [];
        public Dictionary<string, SourceRefusal> Refusals { get; } = new(StringComparer.Ordinal);
    }

    private sealed record PendingSourcePublication(ActivityDefinition Definition, ActivityDefinitionVersion Version);

    private sealed record SourceRefusal(ActivityDefinition Definition, ActivityDefinitionVersion Version, IReadOnlyList<ActivityDiagnostic> Diagnostics);

    private IActivitySourceVersionPublisher? SingleSourceVersionPublisher()
    {
        var publishers = (sourceVersionPublishers ?? []).Take(2).ToArray();
        return publishers.Length switch
        {
            0 => null,
            1 => publishers[0],
            _ => throw new InvalidOperationException("Only one source-owned activity publication bridge may be registered.")
        };
    }

    private static DesignOperationKey CreateOperationKey(string operation, IActivityDefinitionVersion version)
    {
        // A reconciliation operation must survive a process restart and must never derive from target
        // document identifiers. Source provenance, activity type and the contract hash
        // are immutable inputs, so the same source contribution reuses this exact operation key.
        var material = string.Join(
            '\u001f',
            "activity-reconciliation:v1",
            operation,
            version.SourceKind,
            version.SourceId,
            version.Definition.ActivityTypeKey,
            version.Version,
            version.Hash ?? string.Empty);
        var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(material));
        return new DesignOperationKey($"activity-reconciliation:{operation}:{Convert.ToHexString(digest)}");
    }

    private void HandleHashMatchedDuplicate(ActivityDefinition definition, string version)
    {
        switch (options.Value.DuplicateHandling)
        {
            case DuplicateHandling.Throw:
                throw new InvalidOperationException(
                    $"Activity definition '{definition.ActivityTypeKey}' (id = '{definition.Id}') already has version {version} persisted with the same contract.");

            case DuplicateHandling.Skip:
                LogSkipDuplicate(definition.Id, definition.ActivityTypeKey, version);
                break;

            default:
                // An out-of-range value (a future member, or an unchecked cast) is a programming error,
                // not a data condition. Fail-fast rather than silently drop the duplicate (issue #417 item 4b).
                throw new InvalidOperationException(
                    $"Unknown {nameof(DuplicateHandling)} value '{options.Value.DuplicateHandling}'.");
        }
    }

    private void LogSkipDuplicate(string definitionId, string activityTypeKey, string version)
    {
        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation(
                "Reconciliation: skipping hash-matched duplicate. Definition '{key}' (id = '{id}'), version {v}.",
                activityTypeKey, definitionId, version);
    }

    /// <summary>
    /// In-loop mutable projection of the persisted definitions, seeded by the prefetch and updated on
    /// every create. Reproduces <c>IActivityDefinitionStore.FindByIdOrActivityTypeKeyAsync</c> exactly:
    /// match by surrogate Id, else by natural key, and throw the identical identity-collision
    /// <see cref="InvalidOperationException"/> when a matched row's identity contradicts the request.
    /// </summary>
    private sealed class DefinitionIndex
    {
        private readonly Dictionary<string, ActivityDefinition> _byId = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ActivityDefinition> _byActivityTypeKey = new(StringComparer.Ordinal);

        public IEnumerable<string> Ids => _byId.Keys;

        public void SeedRange(IEnumerable<ActivityDefinition> definitions)
        {
            foreach (var definition in definitions)
                Add(definition);
        }

        public void Add(ActivityDefinition definition)
        {
            // First-wins mirrors FirstOrDefault over the seed reads; Id and ActivityTypeKey are each
            // unique in practice so collisions are not expected.
            _byId.TryAdd(definition.Id, definition);
            _byActivityTypeKey.TryAdd(definition.ActivityTypeKey, definition);
        }

        public ActivityDefinition? Find(string definitionId, string activityTypeKey)
        {
            // Prefer the surrogate-Id match, then the natural-key match — the two disjuncts of the
            // original Id-OR-key store query.
            var definition = _byId.GetValueOrDefault(definitionId) ?? _byActivityTypeKey.GetValueOrDefault(activityTypeKey);

            if (definition is null)
                return null;

            // Sanity check: if the surrogate Id matched but the natural key disagrees (or vice
            // versa), that's a real identity collision. Throw — the source has produced a row
            // whose logical identity contradicts an existing row's.
            var idMatches = definition.Id == definitionId;
            var naturalKeyMatches = definition.ActivityTypeKey == activityTypeKey;

            if (!idMatches && !naturalKeyMatches)
            {
                throw new InvalidOperationException(
                    $"Activity definition identity mismatch. Trying to reconcile definition (id = '{definitionId}', ActivityTypeKey = '{activityTypeKey}'); found existing definition (id = '{definition.Id}', ActivityTypeKey = '{definition.ActivityTypeKey}').");
            }

            return definition;
        }
    }

    /// <summary>
    /// In-loop mutable projection of the persisted versions keyed by <c>(DefinitionId, SemVerSortKey)</c>,
    /// seeded by the prefetch and updated on every create/append. Reproduces
    /// <c>IActivityDefinitionVersionStore.FindByDefinitionAndSortKeyAsync</c>.
    /// </summary>
    private sealed class VersionIndex
    {
        private readonly Dictionary<(string DefinitionId, string SortKey), ActivityDefinitionVersion> _byDefinitionAndSortKey = new();

        public void SeedRange(IEnumerable<ActivityDefinitionVersion> versions)
        {
            foreach (var version in versions)
                Add(version);
        }

        public void Add(ActivityDefinitionVersion version) =>
            _byDefinitionAndSortKey.TryAdd((version.DefinitionId, version.SemVerSortKey), version);

        public ActivityDefinitionVersion? Find(string definitionId, string semVerSortKey) =>
            _byDefinitionAndSortKey.GetValueOrDefault((definitionId, semVerSortKey));
    }
}
