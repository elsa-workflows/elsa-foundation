using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Reads workflows for hosts and operators, each time from one snapshot.</summary>
internal sealed partial class ReadStore(Func<EngineDb> create) : ActorProjectionReader(create), IReadStore
{
    protected override (byte[]? First, byte[]? Second) SelectKeys(KeyValuePair<string, string> label) => WorkflowSearchKeys.Narrow(label);

    public Task<IReadOnlyList<PendingRootStartHeader>> ReadPendingStartsAsync(string tenant, string? after, int limit, CancellationToken token) =>
        PendingAsync(tenant, after, limit, static (reference, type, data) => new PendingRootStartHeader(reference, type, data), token);

    public async Task<ActorTerminalOutput?> ReadTerminalOutputAsync(string tenant, string reference, long endedAt, bool includeValues, CancellationToken token)
    {
        await using var snapshot = await OpenAsync(token);
        return await snapshot.Engine.Set<TerminalOutputEntity>()
            .Where(row => row.Tenant == tenant && row.Reference == reference && row.CapturedAt == endedAt)
            .Select(row => new ActorTerminalOutput(row.CapturedAt, row.Names, row.Output == null, includeValues ? row.Output : null))
            .SingleOrDefaultAsync(token);
    }

    public async Task<ActorPlaybackPage?> ReadPlaybackAsync(string tenant, string reference, ActorPlaybackQuery query, CancellationToken token)
    {
        await using var snapshot = await OpenAsync(token);
        return await snapshot.FindJournalAsync(tenant, reference, token) is { } workflow
            ? await new PlaybackReader(snapshot, workflow).ReadAsync(query, token) : null;
    }

    public async Task<RecordedValueList> ListRecordedValuesAsync(string tenant, string reference, string activityExecution, CancellationToken token)
    {
        await using var snapshot = await OpenAsync(token);
        var rows = await snapshot.Engine.Set<RecordedValueEntity>()
            .Where(row => row.Tenant == tenant && row.Reference == reference && row.ActivityExecution == activityExecution)
            .OrderBy(row => row.Revision).ThenBy(row => row.Ordinal)
            .Select(row => ValueTuple.Create(new ActorRecordedValue(row.Revision, row.Ordinal, (ActorRecordedValueKind)row.Kind, row.Key, activityExecution,
                row.RecordedAt, (ActorRecordedValueStatus)row.Status, row.Size), row.ExpiresAt))
            .ToListAsync(token);
        return new(rows, snapshot.Now);
    }
}
