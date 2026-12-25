using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Publishing.Api.Tests.Support;

internal sealed class InMemoryWorkflowTestScopeStore : IWorkflowTestScopeStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, WorkflowTestScopeRecord> _scopes = new(StringComparer.Ordinal);

    public ValueTask<WorkflowTestScopeRecord> CreateAsync(
        WorkflowTestScope scope,
        DateTimeOffset createdAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _scopes.TryGetValue(scope.ScopeId, out var existing);
            var record = WorkflowTestScopeTransitions.Create(existing, scope, createdAt);
            _scopes[scope.ScopeId] = record;
            return ValueTask.FromResult(record);
        }
    }

    public ValueTask<WorkflowTestScopeRecord?> FindAsync(
        string scopeId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _scopes.TryGetValue(scopeId, out var record);
            return ValueTask.FromResult(record);
        }
    }

    public ValueTask<WorkflowTestScopeCloseResult> CloseAsync(
        WorkflowTestScopeCloseRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _scopes.TryGetValue(request.ScopeId, out var existing);
            var result = WorkflowTestScopeTransitions.Close(existing, request);
            if (result.Record is not null)
                _scopes[request.ScopeId] = result.Record;
            return ValueTask.FromResult(result);
        }
    }

    public ValueTask<WorkflowTestScopeRecord> CompleteAsync(
        string scopeId,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_scopes.TryGetValue(scopeId, out var existing))
                throw new InvalidOperationException("The workflow test scope was not found for closure completion.");
            var record = WorkflowTestScopeTransitions.Complete(existing, completedAt);
            _scopes[scopeId] = record;
            return ValueTask.FromResult(record);
        }
    }

    public ValueTask<WorkflowTestScopePage> QueryAsync(
        WorkflowTestScopePageQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        query.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var candidates = _scopes.Values
                .Where(record => query.State is { } state
                    ? record.State == state
                    : record.State == WorkflowTestScopeState.Closing ||
                      record.State == WorkflowTestScopeState.Open && record.Scope.IsExpired(query.ObservedAt))
                .Where(record => query.ContinuationToken is null ||
                    StringComparer.Ordinal.Compare(record.Scope.ScopeId, query.ContinuationToken) > 0)
                .OrderBy(record => record.Scope.ScopeId, StringComparer.Ordinal)
                .Take(query.PageSize + 1)
                .ToArray();
            var items = candidates.Take(query.PageSize).ToArray();
            var continuation = candidates.Length > query.PageSize ? items[^1].Scope.ScopeId : null;
            return ValueTask.FromResult(new WorkflowTestScopePage(items, continuation));
        }
    }
}
