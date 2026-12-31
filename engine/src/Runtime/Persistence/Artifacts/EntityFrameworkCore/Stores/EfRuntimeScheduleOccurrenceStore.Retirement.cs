using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

internal sealed partial class EfRuntimeScheduleOccurrenceStore
{
    private sealed record RetiredOccurrence(string OccurrenceId, string ActorReference, string IntentFingerprint,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? AttemptDeadlineUtcTicks = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RuntimeScheduleOccurrenceOrigin? Origin = null);

    public ValueTask<RuntimeScheduleOccurrenceCursor?> ReadMaterializedTailAsync(TriggerScope scope, CancellationToken cancellationToken = default) =>
        ReadTailAsync(scope, materialized: true, cancellationToken);

    public ValueTask<IReadOnlyList<RuntimeScheduleMaterializedOccurrence>> ListMaterializedAsync(TriggerScope scope,
        RuntimeScheduleOccurrenceCursor? after, int limit, CancellationToken cancellationToken = default) =>
        ReadMaterializedPageAsync(scope, after, null, limit, cancellationToken);

    public ValueTask<IReadOnlyList<RuntimeScheduleMaterializedOccurrence>> ListMaterializedAsync(TriggerScope scope,
        RuntimeScheduleOccurrenceCursor? after, RuntimeScheduleOccurrenceCursor through, int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(through);
        return ReadMaterializedPageAsync(scope, after, through, limit, cancellationToken);
    }

    private async ValueTask<IReadOnlyList<RuntimeScheduleMaterializedOccurrence>> ReadMaterializedPageAsync(TriggerScope scope,
        RuntimeScheduleOccurrenceCursor? after, RuntimeScheduleOccurrenceCursor? through, int limit, CancellationToken token)
    {
        var page = await ReadPageAsync(scope, after, through, limit, materialized: true, token);
        return page.Select(row => new RuntimeScheduleMaterializedOccurrence(ReadScoped(row, scope), row.ActorReference!,
            new(row.AcceptedAtUtcTicks, row.Id))).ToArray();
    }

    public async ValueTask<bool> TryRetireAsync(RuntimeScheduleOccurrence occurrence, string actorReference,
        Func<RuntimeScheduleOccurrence, string, CancellationToken, ValueTask<bool>> confirmRetired,
        CancellationToken cancellationToken = default)
    {
        Validate(occurrence);
        ArgumentNullException.ThrowIfNull(confirmRetired);
        if (!IsReference(actorReference)) throw new ArgumentException("Invalid scheduled actor reference.", nameof(actorReference));
        var scope = Bind(occurrence.Scope);
        var id = CompositeId(scope, occurrence.Id);
        var current = await RequireMaterializedAsync();
        if (current.RetiredAtUtcTicks is not null) return true;
        var schemaVersion = RuntimeSchemaWriteVersion.For(context, RuntimeScheduleOccurrenceEfModule.SchemaFamily,
            RuntimeScheduleOccurrenceEfModule.SchemaVersion, current.SchemaVersion);
        if (!await confirmRetired(occurrence, actorReference, cancellationToken)) return false;

        _ = Read(current, scope, out var acceptedDeadline);
        var content = RuntimeArtifactJson.Serialize(new RetiredOccurrence(occurrence.Id, actorReference, IntentFingerprint(occurrence),
            acceptedDeadline > occurrence.AcceptBefore.UtcTicks ? acceptedDeadline : null, occurrence.Origin));
        var retiredAt = clock.GetUtcNow().UtcTicks;
        var count = await context.EngineScheduleOccurrences.Where(row => row.Id == id && row.Revision == current.Revision &&
                row.ActorReference == actorReference && row.RetiredAtUtcTicks == null && row.ContentJson == current.ContentJson)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.RetiredAtUtcTicks, retiredAt)
                .SetProperty(row => row.ContentJson, content).SetProperty(row => row.ArtifactId, string.Empty)
                .SetProperty(row => row.SchemaVersion, schemaVersion).SetProperty(row => row.Revision, row => row.Revision + 1), cancellationToken);
        return count == 1 || (await RequireMaterializedAsync()).RetiredAtUtcTicks is not null;

        async Task<RuntimeScheduleOccurrenceEntity> RequireMaterializedAsync()
        {
            var row = await RequireOccurrenceAsync(scope, id, occurrence, cancellationToken);
            if (row.ActorReference != actorReference)
                throw new InvalidDataException("Retirement requires the exact acknowledged scheduled workflow birth.");
            return row;
        }
    }

    public async ValueTask<int> DeleteRetiredAsync(TriggerScope scope, DateTimeOffset retiredBefore, int limit, CancellationToken cancellationToken = default)
    {
        RequirePageLimit(limit);
        var before = retiredBefore.UtcTicks;
        var ids = await TenantOccurrences(scope).Where(row => row.RetiredAtUtcTicks < before).OrderBy(row => row.RetiredAtUtcTicks)
            .Select(row => row.Id).Take(limit).ToArrayAsync(cancellationToken);
        return ids.Length == 0 ? 0 : await context.EngineScheduleOccurrences.Where(row => ids.Contains(row.Id)).ExecuteDeleteAsync(cancellationToken);
    }

    private static bool MatchesOccurrence(RuntimeScheduleOccurrenceEntity row, string scope, RuntimeScheduleOccurrence occurrence)
    {
        if (!HasReceipt(row)) return Read(row, scope) == occurrence;
        var retired = ReadRetired(row, scope);
        return MatchesRetired(row, retired, occurrence);
    }

    private static bool MatchesAcceptedAttempt(RuntimeScheduleOccurrenceEntity row, string scope,
        RuntimeScheduleOccurrence candidate, RuntimeScheduleOccurrence origin)
    {
        if (!HasReceipt(row))
        {
            var accepted = Read(row, scope);
            // The first attempt chose the group. A host with other settings may have chosen another one for this attempt.
            return accepted == candidate with { Group = accepted.Group } || accepted == origin with { Group = accepted.Group } ||
                MatchesOrigin(accepted.Origin, origin);
        }
        var retired = ReadRetired(row, scope);
        return MatchesRetired(row, retired, candidate) || MatchesRetired(row, retired, origin) ||
            MatchesOrigin(retired.Origin, origin) && MatchesAcceptanceTime(row.AcceptedAtUtcTicks, origin, retired.AttemptDeadlineUtcTicks);
    }

    // A skipped occurrence is retired too, but had no run, and keeps its accepted content.
    private static bool HasReceipt(RuntimeScheduleOccurrenceEntity row) => row is { ActorReference: not null, RetiredAtUtcTicks: not null };

    private static bool MatchesOrigin(RuntimeScheduleOccurrenceOrigin? link, RuntimeScheduleOccurrence origin) =>
        link is not null && link.TenantId == origin.Scope.TenantId && link.Fingerprint == IntentFingerprint(origin);

    private static RetiredOccurrence ReadRetired(RuntimeScheduleOccurrenceEntity row, string scope)
    {
        if (EfSchemaVersion.NotReadable(RuntimeScheduleOccurrenceEfModule.Chain, row.SchemaVersion) || row.Revision != 3 ||
            row.RetiredAtUtcTicks <= 0 || !IsReference(row.ActorReference) || row.ArtifactId != string.Empty)
            throw new InvalidDataException("The schedule retirement receipt has an invalid physical state.");
        var retired = RuntimeArtifactJson.Deserialize<RetiredOccurrence>(row.ContentJson);
        var tenantKey = Decode(row.TenantKey);
        var tenant = JsonSerializer.Deserialize<string>(tenantKey);
        var tenantScope = new TriggerScope(new(scope), tenant);
        if (retired.ActorReference != row.ActorReference || !IsReference(retired.IntentFingerprint) ||
            retired.OccurrenceId is not { Length: 64 } identity || identity.AsSpan().IndexOfAnyExcept("0123456789abcdef") >= 0 ||
            retired.Origin is { } origin && (!IsReference(origin.Fingerprint) ||
                RuntimeScheduleControl.CanonicalScope(tenantScope) !=
                RuntimeScheduleControl.CanonicalScope(tenantScope with { TenantId = origin.TenantId })) ||
            row.Id != CompositeId(scope, retired.OccurrenceId) || row.ScopeKey != Encode(scope) || row.ScopeKeyHash != Hash(scope) ||
            row.TenantKeyHash != Hash(tenantKey) || tenantKey != JsonSerializer.Serialize(tenant))
            throw new InvalidDataException("The schedule retirement receipt differs from its physical identity.");
        return retired;
    }

    private static bool MatchesRetired(RuntimeScheduleOccurrenceEntity row, RetiredOccurrence retired,
        RuntimeScheduleOccurrence occurrence) =>
        row.TenantKey == Encode(JsonSerializer.Serialize(occurrence.Scope.TenantId)) && retired.OccurrenceId == occurrence.Id &&
        retired.IntentFingerprint == IntentFingerprint(occurrence) &&
        MatchesAcceptanceTime(row.AcceptedAtUtcTicks, occurrence, retired.AttemptDeadlineUtcTicks);

    private static string IntentFingerprint(RuntimeScheduleOccurrence occurrence) =>
        Hash(RuntimeArtifactJson.Serialize(occurrence with
        {
            Due = occurrence.Due.ToUniversalTime(), AcceptBefore = occurrence.AcceptBefore.ToUniversalTime(), Group = 0
        }));
}
