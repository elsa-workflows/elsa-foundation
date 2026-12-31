using Elsa.Agent.Core.Sources;
using Elsa.Persistence.Core;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.Core.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Agent.Persistence.EntityFrameworkCore.Stores;

/// <summary>Typed Agent adapter over the same revision engine used by Workflow authoring.</summary>
internal sealed class EfAgentSources<TContext>(TContext db, IPersistenceAccessContextAccessor access) : IAgentSourceReader, IAgentSourceWriter where TContext : DbContext
{
    private EfSourceRevisions Store()
    {
        if (access.Current.AcrossScopes) throw new SourceRevisionException("scope-required");
        return new(db, new("authoring", access.Current.Scope?.Value, "agent", "agent-design"), singleCopyPerSource: true);
    }

    private static AgentSourceDraft View(SourceWorkingCopy row) => new(row.SourceId, row.CopyId, row.Name, row.Revision, AgentSourceContentFormat.Read(row.Profile, row.Content));

    private static AgentSourceRevision View(SourceSnapshot row, string copyId) => new(row.Key, row.OperationId, row.Revision, row.Fingerprint, AgentSourceContentFormat.Read(row.Profile, row.Content)) { SourceCopyId = copyId };

    public async Task<AgentSourceDraft?> FindAsync(string agentId, string draftId, CancellationToken cancellationToken = default)
    {
        var row = await Store().FindAsync(agentId, draftId, cancellationToken);
        return row is null ? null : View(row);
    }

    public async Task<AgentSourceRevision?> FindRevisionAsync(string agentId, string draftId, string snapshotId, CancellationToken cancellationToken = default)
    {
        var row = await Store().FindSnapshotAsync(agentId, draftId, snapshotId, cancellationToken);
        return row is null ? null : View(row, draftId);
    }

    public async Task<AgentSourceRevision?> FindSourceRevisionAsync(string agentId, string snapshotId, CancellationToken cancellationToken = default)
    {
        var row = await Store().FindSourceSnapshotAsync(agentId, snapshotId, cancellationToken);
        return row is null ? null : View(row.Snapshot, row.CopyId);
    }

    public async Task<AgentRevisionPage> SourceHistoryAsync(string agentId, int skip = 0, int take = 50, CancellationToken cancellationToken = default)
    {
        var page = await Store().HistorySourceAsync(agentId, skip, take, cancellationToken);
        return new(page.Total, page.Items.Select(row => View(row.Snapshot, row.CopyId)).ToArray());
    }

    public async Task<AgentSourcePage> ListAsync(string? search, int skip, int take, CancellationToken cancellationToken = default)
    {
        var page = await Store().ListAsync(search, skip, take, cancellationToken);
        return new(page.Total, page.Items.Select(View).ToArray());
    }

    public async Task<AgentDefinitionPage> ListDefinitionsAsync(string? search, int skip, int take, CancellationToken cancellationToken = default)
    {
        var page = await Store().ListSourcesAsync(search, skip, take, cancellationToken);
        return new(page.Total, page.Items.Select(row => new AgentDefinitionView(row.SourceId, row.Name, row.CopyId,
            row.Discarded ? null : row.CopyId, row.Discarded ? null : row.Revision)).ToArray());
    }

    public async Task<IReadOnlyList<AgentSourceRevision>> HistoryAsync(string agentId, string draftId, int skip = 0, int take = 100, CancellationToken cancellationToken = default) =>
        (await Store().HistoryAsync(agentId, draftId, skip, take, cancellationToken)).Select(row => View(row, draftId)).ToArray();

    public async Task<AgentSourceDraft> CreateAsync(string agentId, string draftId, string name, AgentSourceContent content, CancellationToken cancellationToken = default) =>
        View(await Store().CreateAsync(agentId, draftId, name, AgentSourceContentFormat.Profile, AgentSourceContentFormat.Write(content), cancellationToken));

    public async Task<AgentSourceDraft> ForkAsync(string agentId, string draftId, string snapshotId, string newAgentId, string newDraftId, string name, CancellationToken cancellationToken = default) =>
        View(await Store().ForkAsync(agentId, draftId, snapshotId, newAgentId, newDraftId, name, cancellationToken));

    public async Task<AgentSourceDraft> SaveAsync(string agentId, string draftId, long expectedRevision, string name, AgentSourceContent content, CancellationToken cancellationToken = default) =>
        View(await Store().SaveAsync(agentId, draftId, expectedRevision, name, AgentSourceContentFormat.Profile, AgentSourceContentFormat.Write(content), cancellationToken));

    public async Task<AgentSourceRevision> CaptureAsync(string agentId, string draftId, long expectedRevision, string operationId, CancellationToken cancellationToken = default) =>
        View(await Store().CaptureAsync(agentId, draftId, expectedRevision, operationId, cancellationToken), draftId);

    public Task DiscardAsync(string agentId, string draftId, long expectedRevision, CancellationToken cancellationToken = default) =>
        Store().DiscardAsync(agentId, draftId, expectedRevision, cancellationToken);
}
