using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Dispatch;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

/// <summary>Checks in the caller's transaction that a test scope still admits work.</summary>
internal static class EfWorkflowTestScopeGuard
{
    internal static async ValueTask<(Entities.WorkflowTestScopeEntity Row, WorkflowTestScopeRecord Record)> RequireOpenAsync(
        RuntimeDbContext context, WorkflowTestScope expected, DateTimeOffset occurredAt, string accessScope,
        CancellationToken cancellationToken)
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Test-scope admission requires the caller-owned EF transaction.");
        var row = await context.WorkflowTestScopes.SingleOrDefaultAsync(candidate =>
                candidate.Id == WorkflowTestScopeEfSupport.Id(accessScope, expected.ScopeId) &&
                candidate.AccessScopeKey == EfRelationalIdentity.Encode(accessScope) &&
                candidate.AccessScopeKeyHash == EfRelationalIdentity.Hash(accessScope) &&
                candidate.ScopeId == EfRelationalIdentity.Encode(expected.ScopeId) &&
                candidate.ScopeIdHash == EfRelationalIdentity.Hash(expected.ScopeId),
            cancellationToken);
        var record = row is null ? null : WorkflowTestScopeEfSupport.Read(row, accessScope, expected.ScopeId);
        WorkflowTestScopeAdmission.EnsureOpen(record, expected, occurredAt);
        return (row!, record!);
    }
}
