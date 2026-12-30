using System.Text.Json;
using Elsa.Actors.Core;
using Elsa.Foundation.Identity.Core.Security;
using Elsa.Workflows.Runtime.Api.Contracts;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using static Elsa.Workflows.Engine.Hosting.Tests.EnginePublishedExecuteTests;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EngineRunVariablesTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Opening_a_run_is_audited_only_for_a_reader_who_sees_its_values(bool values)
    {
        var executable = Orders();
        var waiting = await NativeTurn.StartAsync(MapShipped(executable));
        var reads = new Reads((Run("suspended", ActorStatus.Running, executable.Identity.ArtifactId, suspended: true), JsonSerializer.Serialize(waiting.Native)));
        var events = new CapturedAudit();
        var services = new ServiceCollection();
        ConfigureShell(services, reads, values);
        services.AddSingleton<IAuditEventSink>(events);
        await using var shell = services.BuildServiceProvider();
        await ((InMemoryWorkflowExecutableStore)shell.GetRequiredService<IWorkflowExecutableStore>()).SaveAsync(executable);

        await DetailsAsync(shell, "suspended");

        if (!values)
        {
            Assert.Empty(events.Items);
            return;
        }
        var opened = Assert.Single(events.Items);
        Assert.Equal((AuditEventCategory.DataAccess, "workflow-values.run", AuditEventOutcome.Success, "reader", "suspended", Tenant),
            (opened.Category, opened.Action, opened.Outcome, opened.Actor, opened.Target, opened.TenantId));
        Assert.Equal(new Dictionary<string, string> { ["RequestId"] = "request" }, opened.Detail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reading_a_recorded_value_is_audited_whether_it_is_allowed_or_refused(bool allowed)
    {
        var executable = Orders();
        var reads = new Reads((Run("run", ActorStatus.Running, executable.Identity.ArtifactId), "{}")) { RecordedValue = JsonSerializer.SerializeToUtf8Bytes(Canary) };
        var events = new CapturedAudit();
        var services = new ServiceCollection();
        ConfigureShell(services, reads, allowed);
        services.AddSingleton<IAuditEventSink>(events);
        await using var shell = services.BuildServiceProvider();
        await using var request = shell.CreateAsyncScope();

        var read = await request.ServiceProvider.GetRequiredService<IActivityExecutionValuePayloadReader>().ReadAsync("run", "step", "7-1");

        Assert.Equal(allowed ? Canary : null, read.Value?.Payload.GetString());
        var opened = Assert.Single(events.Items);
        Assert.Equal(("workflow-values.payload", allowed ? AuditEventOutcome.Success : AuditEventOutcome.Denied, "reader", "run"),
            (opened.Action, opened.Outcome, opened.Actor, opened.Target));
        Assert.Equal(new Dictionary<string, string> { ["ActivityExecutionId"] = "step", ["EvidenceId"] = "7-1", ["RequestId"] = "request" }, opened.Detail);
    }
}
