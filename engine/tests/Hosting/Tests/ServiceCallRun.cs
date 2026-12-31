using Elsa.Workflows.Engine.Serving;
using System.Net;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Actors.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>One workflow that calls the service, on one SQLite host.</summary>
internal sealed class ServiceCallRun(DirectoryInfo directory, CancellationTokenSource deadline) : IAsyncDisposable
{
    private Microsoft.AspNetCore.Builder.WebApplication? _app;
    private string _run = "";

    internal EngineWorkerClusterTests.HeldReceiver Receiver { get; private set; } = null!;
    internal EngineWorkerClusterTests.Call[] ServiceCalls => [.. Receiver.Calls.Where(call => call.Branch == "service")];
    internal IJobRunner Runner => _app!.Services.GetRequiredService<IJobRunner>();
    private EngineShellRuntime Shell => _app!.Services.GetRequiredService<EngineShellRuntime>();

    internal static async Task<ServiceCallRun> StartAsync(Func<EngineWorkerClusterTests.Call, int, HttpStatusCode> answer, int? jobAttempts = null,
        TimeSpan? retryDelay = null, string activity = CallService.Type, bool detached = false, IJobDispatcher? dispatcher = null,
        bool holdCalls = false, int jobsPerHost = 2, TimeSpan? timeLimit = null, TimeSpan? totalLimit = null, int? lostJobAttempts = null)
    {
        var run = new ServiceCallRun(Directory.CreateTempSubdirectory("elsa-job-retry-"), new(TimeSpan.FromSeconds(60)));
        try
        {
            await run.StartHostAsync(answer, jobAttempts, retryDelay, activity, detached, dispatcher, holdCalls, jobsPerHost, timeLimit, totalLimit, lostJobAttempts);
            return run;
        }
        catch
        {
            await run.DisposeAsync();
            throw;
        }
    }

    private async Task StartHostAsync(Func<EngineWorkerClusterTests.Call, int, HttpStatusCode> answer, int? jobAttempts, TimeSpan? retryDelay,
        string activity, bool detached, IJobDispatcher? dispatcher, bool holdCalls, int jobsPerHost, TimeSpan? timeLimit, TimeSpan? totalLimit, int? lostJobAttempts)
    {
        var token = deadline.Token;
        var settings = new EngineWorkerClusterNode.Settings("host", $"Data Source={Path.Combine(directory.FullName, "runtime.db")};Pooling=False",
            Provider: "Sqlite", EngineDatabase: Path.Combine(directory.FullName, "engine.db"), HostCapacity: jobsPerHost, JobAttempts: jobAttempts, LostJobAttempts: lostJobAttempts, ServiceRetryDelay: retryDelay);
        Receiver = await EngineWorkerClusterTests.HeldReceiver.StartAsync(() => TimeSpan.Zero, token);
        Receiver.Answer = (call, earlier) => call.Branch == "service" ? answer(call, earlier) : HttpStatusCode.OK;
        if (!holdCalls) Receiver.ReleaseAll();
        await EngineWorkerClusterNode.PublishAsync(settings,
            [EngineWorkerClusterNode.ServiceCall("jobs", Receiver.Address, PersistenceMode.Balanced, activity, detached, timeLimit, totalLimit)], token);
        _app = EngineWorkerClusterNode.Build(settings, dispatcher);
        await Shell.StartAsync(token);
        await _app.StartAsync(token);
        using var http = new HttpClient { BaseAddress = new(_app.Urls.Single()) };
        _run = (await EngineWorkerClusterNode.ExecuteAsync(http, "jobs", token)).WorkflowExecutionId!;
    }

    /// <summary>The host is told to stop. Nothing has stopped the engine yet.</summary>
    internal void AnnounceStop() => _app!.Lifetime.StopApplication();

    internal async Task<(ActorStatus Status, string? Fault)> WaitForEndAsync()
    {
        await using var scope = await _app!.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(EngineWorkerClusterNode.Scope);
        var runs = scope.ServiceProvider.GetRequiredService<EngineRuns>();
        while (true)
        {
            // The run has no row before its first turn.
            if ((await runs.GetAsync(new(_run), deadline.Token)).Run is { View.Header: { EndedAt: not null } header } run)
                return (header.Status, run.Run.SubStatus);
            await Task.Delay(20, deadline.Token);
        }
    }

    /// <summary>Waits until the failed job waits for its next attempt.</summary>
    internal Task WaitForRetryAsync() => WaitForJobAsync("FailedAttempts = 1 AND AvailableAt IS NOT NULL");

    /// <summary>Waits until the running job has ended and the next one waits for a host.</summary>
    internal Task WaitForNextJobAsync() => WaitForJobAsync(
        "Slot IS NULL AND AttemptNumber = 0 AND ReceiptUntil IS NULL AND NOT EXISTS (SELECT 1 FROM elsa_engine_worker_assignment WHERE Slot IS NOT NULL)");

    private async Task WaitForJobAsync(string condition)
    {
        await using var connection = new SqliteConnection($"Data Source={Path.Combine(directory.FullName, "engine.db")};Pooling=False;Mode=ReadOnly");
        await connection.OpenAsync(deadline.Token);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT EXISTS (SELECT 1 FROM elsa_engine_worker_assignment WHERE {condition})";
        while (await command.ExecuteScalarAsync(deadline.Token) is not 1L) await Task.Delay(20, deadline.Token);
    }

    internal async Task CancelAsync()
    {
        using var http = new HttpClient { BaseAddress = new(_app!.Urls.Single()) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/instances/{_run}/cancel");
        request.Headers.Add("X-Fixture-Subject", "accepted");
        request.Headers.Add("X-Fixture-Manage", "yes");
        using var response = await http.SendAsync(request, deadline.Token);
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(deadline.Token)}");
    }

    internal Task StopHostAsync() => Shell.StopAsync(CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await StopHostAsync();
            await _app.DisposeAsync();
        }
        if (Receiver is not null) await Receiver.DisposeAsync();
        deadline.Dispose();
        directory.Delete(recursive: true);
    }
}
