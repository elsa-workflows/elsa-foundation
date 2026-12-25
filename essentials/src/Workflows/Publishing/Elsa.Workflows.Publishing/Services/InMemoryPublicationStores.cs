using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;

namespace Elsa.Workflows.Publishing.Services;

public sealed class InMemoryPublicationRecordStore : IPublicationRecordStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, PublicationRecord> _records = new(StringComparer.Ordinal);

    public bool SupportsDefinitionIdLookup => true;

    public ValueTask SaveAsync(PublicationRecord publication, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(publication);
        ArgumentException.ThrowIfNullOrWhiteSpace(publication.PublicationId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_records.TryGetValue(publication.PublicationId, out var existing) && existing != publication)
                throw new PublicationRecordAlreadyExistsException(publication.PublicationId);
            _records[publication.PublicationId] = publication;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<PublicationRecord?> FindAsync(string publicationId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicationId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return ValueTask.FromResult(_records.GetValueOrDefault(publicationId));
    }

    public ValueTask<IReadOnlyCollection<PublicationRecord>> FindByIdsAsync(
        IReadOnlyCollection<string> publicationIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(publicationIds);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var publicationId in publicationIds)
            ArgumentException.ThrowIfNullOrWhiteSpace(publicationId);
        var requested = publicationIds.ToHashSet(StringComparer.Ordinal);
        lock (_gate)
            return ValueTask.FromResult<IReadOnlyCollection<PublicationRecord>>(_records.Values
                .Where(publication => requested.Contains(publication.PublicationId))
                .OrderBy(publication => publication.PublicationId, StringComparer.Ordinal)
                .ToArray());
    }

    public ValueTask<IReadOnlyCollection<PublicationRecord>> ListBySlotAsync(string slotId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slotId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return ValueTask.FromResult<IReadOnlyCollection<PublicationRecord>>(_records.Values
                .Where(publication => StringComparer.Ordinal.Equals(publication.SlotId, slotId))
                .OrderBy(publication => publication.CreatedAt)
                .ThenBy(publication => publication.PublicationId, StringComparer.Ordinal)
                .ToArray());
    }

    public ValueTask<IReadOnlyCollection<PublicationRecord>> ListByDefinitionIdsAsync(
        IReadOnlyCollection<string> workflowDefinitionIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workflowDefinitionIds);
        cancellationToken.ThrowIfCancellationRequested();
        if (workflowDefinitionIds.Count == 0)
            return ValueTask.FromResult<IReadOnlyCollection<PublicationRecord>>([]);
        foreach (var workflowDefinitionId in workflowDefinitionIds)
            ArgumentException.ThrowIfNullOrWhiteSpace(workflowDefinitionId);
        var wanted = workflowDefinitionIds.ToHashSet(StringComparer.Ordinal);
        lock (_gate)
            return ValueTask.FromResult<IReadOnlyCollection<PublicationRecord>>(_records.Values
                .Where(publication => wanted.Contains(publication.WorkflowDefinitionId))
                .OrderBy(publication => publication.CreatedAt)
                .ThenBy(publication => publication.PublicationId, StringComparer.Ordinal)
                .ToArray());
    }

    public ValueTask<bool> TryTransitionAsync(PublicationRecord publication, PublicationStatus expectedStatus, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(publication);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_records.TryGetValue(publication.PublicationId, out var current) || current.Status != expectedStatus)
                return ValueTask.FromResult(false);
            EnsureSameIdentity(current, publication);
            _records[publication.PublicationId] = publication;
            return ValueTask.FromResult(true);
        }
    }

    private static void EnsureSameIdentity(PublicationRecord current, PublicationRecord next)
    {
        if (current.PublicationId != next.PublicationId || current.SlotId != next.SlotId ||
            current.WorkflowDefinitionId != next.WorkflowDefinitionId ||
            current.WorkflowDefinitionVersionId != next.WorkflowDefinitionVersionId ||
            current.SlotName != next.SlotName ||
            current.ArtifactId != next.ArtifactId || current.RequestFingerprint != next.RequestFingerprint || current.ExpectedSlotRevision != next.ExpectedSlotRevision ||
            current.CreatedAt != next.CreatedAt)
            throw new InvalidOperationException("A publication lifecycle transition cannot change immutable publication identity.");
    }
}

public sealed class InMemoryPublicationPolicyStore : IPublicationPolicyStore
{
    private const string HostKey = "\0host";
    private readonly Lock _gate = new();
    private readonly Dictionary<string, PublicationPolicy> _policies = new(StringComparer.Ordinal);

    public bool SupportsBatchDefinitionLookup => true;

    public ValueTask<PublicationPolicy?> FindAsync(string? workflowDefinitionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return ValueTask.FromResult(_policies.GetValueOrDefault(Key(workflowDefinitionId)));
    }

    public ValueTask<IReadOnlyDictionary<string, PublicationPolicy>> FindByDefinitionIdsAsync(
        IReadOnlyCollection<string> workflowDefinitionIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workflowDefinitionIds);
        cancellationToken.ThrowIfCancellationRequested();
        var ids = workflowDefinitionIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        lock (_gate)
        {
            IReadOnlyDictionary<string, PublicationPolicy> policies = ids
                .Where(id => _policies.ContainsKey(Key(id)))
                .ToDictionary(id => id, id => _policies[Key(id)], StringComparer.Ordinal);
            return ValueTask.FromResult(policies);
        }
    }

    public ValueTask<PublicationPolicyWriteResult> TrySaveAsync(PublicationPolicy policy, long expectedRevision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedRevision);
        ArgumentException.ThrowIfNullOrWhiteSpace(policy.DefaultSlotName);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var key = Key(policy.WorkflowDefinitionId);
            var currentRevision = _policies.TryGetValue(key, out var current) ? current.Revision : 0;
            if (currentRevision != expectedRevision)
                return ValueTask.FromResult(new PublicationPolicyWriteResult(false, current ?? policy));

            var saved = policy with { Revision = currentRevision + 1 };
            _policies[key] = saved;
            return ValueTask.FromResult(new PublicationPolicyWriteResult(true, saved));
        }
    }

    private static string Key(string? workflowDefinitionId) => workflowDefinitionId ?? HostKey;
}
