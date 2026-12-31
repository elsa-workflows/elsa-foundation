using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Actors.Core;
using Elsa.Actors.Hosting;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Elsa.Workflows.Engine.Serving;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>What a host does with a waiting job that it cannot run, or no longer starts.</summary>
public sealed class EngineJobHandlersTests
{
    private static readonly JobRegistration Registered = Register();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_job_of_a_workflow_with_an_unknown_activity_waits_and_is_logged_once(bool registered)
    {
        var workflow = Executable(Node("a", "Acme.SendInvoice"));
        var selection = JsonSerializer.Serialize(workflow.Identity);
        var logger = new Messages();
        var model = new NativeExecutionModel(new WorkflowRegistry(), new NativeExecutionOptions
        {
            ResolveWorkflow = (_, _) => new(NativeExecutableMapper.Map(workflow, EngineHostCapabilities.All, null))
        });
        var handlers = new EngineJobHandlers(new(new(1, 1, null, 10, new Dictionary<string, JobSettings>(), ["default"], new Dictionary<int, string>()), [Registered], logger),
            new PersistenceScope(PersistenceScope.DefaultValue), EmbeddedActorTenant.Bind("default"), model, new WorkflowActor([model]), schedules: null);
        var arguments = registered
            ? JsonSerializer.Serialize(new RegisteredWorkRequest(Registered.Name, null, "a", "w", "effect", TimeSpan.FromMinutes(5)))
            : JsonSerializer.Serialize(new BackgroundArgs(workflow.Identity.ArtifactId, "a", "f", new JsonObject(), "", "effect") { ExecutableSelection = selection });
        var job = new WaitingJob("default", WorkflowActor.ActorType, new("run"), registered ? RegisteredWork.Key("w") : "w",
            JsonSerializer.Serialize(new { Model = NativeExecutionModel.ModelKey, Workflow = workflow.Identity.ArtifactId, ExecutableSelection = selection }),
            JsonSerializer.Serialize(new WorkflowActor.WorkflowJobArguments(NativeExecutionModel.ModelKey, arguments)), Deadline: 0);

        Assert.Null(await handlers.FindAsync(job, CancellationToken.None));
        Assert.Null(await handlers.FindAsync(job, CancellationToken.None));

        Assert.Contains("Acme.SendInvoice", Assert.Single(logger));
    }

    // The log is all that is left of a job that no activity waits for.
    [Fact]
    public void A_job_that_loses_too_many_attempts_is_logged()
    {
        var logger = new Messages();
        var jobs = new EngineJobs(new(1, 1, null, 10, new Dictionary<string, JobSettings>(), ["default"], new Dictionary<int, string>()), [], logger);

        jobs.RefuseLostJob("acme.send-invoice", "run-1", lostAttempts: 9);
        Assert.Empty(logger);
        Assert.Throws<InvalidOperationException>(() => jobs.RefuseLostJob("acme.send-invoice", "run-1", lostAttempts: 10));

        var message = Assert.Single(logger);
        Assert.Contains("acme.send-invoice", message);
        Assert.Contains("run-1", message);
    }

    private sealed class Messages : List<string>, ILogger<EngineJobs>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Add(formatter(state, exception));
    }

    private static JobRegistration Register()
    {
        using var services = new ServiceCollection().AddJob<ServiceCall, ServiceAnswer, ServiceCallHandler>(ServiceCallHandler.Job).BuildServiceProvider();
        return services.GetRequiredService<JobRegistration>();
    }
}
