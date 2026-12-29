using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Executions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class WorkflowExecutableStartSourceResolverTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly InMemoryWorkflowExecutableSourceReferenceStore _references = new();

    [Fact]
    public async Task A_test_run_artifact_cannot_be_started_as_published()
    {
        await _references.SaveAsync(TestRunReference(expiresAt: Now.AddHours(1)));

        Assert.Equal(WorkflowExecutableReferenceRejectionReason.NoLiveReference, (await RefuseAsync(resolver =>
            resolver.ResolvePublishedAsync("artifact", selection: null, new(PersistenceScope.DefaultValue), CancellationToken.None))).Reason);
    }

    [Fact]
    public async Task A_lapsed_test_run_is_reported_as_expired()
    {
        await _references.SaveAsync(TestRunReference(expiresAt: Now.AddSeconds(-1)));

        Assert.Equal(WorkflowExecutableReferenceRejectionReason.Expired, (await RefuseAsync(resolver =>
            resolver.ResolveDirectTestAsync("artifact", new("reference"), new(PersistenceScope.DefaultValue), CancellationToken.None))).Reason);
    }

    private Task<WorkflowExecutableReferenceRejectedException> RefuseAsync(
        Func<WorkflowExecutableStartSourceResolver, ValueTask<WorkflowExecutableSourceReference>> resolve) =>
        Assert.ThrowsAsync<WorkflowExecutableReferenceRejectedException>(() => resolve(new(_references, new FakeTimeProvider(Now))).AsTask());

    private static WorkflowExecutableSourceReference TestRunReference(DateTimeOffset expiresAt) =>
        new("reference", "artifact", "TestRun", "source", null, "definition", "version", "1.0.0", Now.AddHours(-1), null,
            WorkflowExecutableReferenceScope.TestRun, expiresAt);
}
