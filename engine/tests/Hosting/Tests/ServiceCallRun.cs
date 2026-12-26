using Elsa.Workflows.Engine.Serving;
using System.Net;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>One workflow that calls the service, on one SQLite host.</summary>
internal sealed class ServiceCallRun(DirectoryInfo directory, CancellationTokenSource deadline) : IAsyncDisposable
{
    private Microsoft.AspNetCore.Builder.WebApplication? _app;
    private string _run = "";

    internal KernelWorkerClusterTests.HeldReceiver Receiver { get; private set; } = null!;
    internal KernelWorkerClusterTests.Call[] ServiceCalls => [.. Receiver.Calls.Where(call => call.Branch == "service")];
    internal IJobRunner Runner => _app!.Services.GetRequiredService<IJobRunner>();
    private KernelShellRuntime Shell => _app!.Services.GetRequiredService<KernelShellRuntime>();

    internal static async Task<ServiceCallRun> StartAsync(Func<KernelWorkerClusterTests.Call, int, HttpStatusCode> answer, int? jobAttempts = null,
        TimeSpan? retryDelay = null, string activity = CallService.Type, bool detached = false, IJobDispatcher? dispatcher = null,
        bool holdCalls = false, int jobsPerHost = 2)
    {
        var run = new ServiceCallRun(Directory.CreateTempSubdirectory("elsa-job-retry-"), new(TimeSpan.FromSeconds(60)));
        try
        {
            await run.StartHostAsync(answer, jobAttempts, retryDelay, activity, detached, dispatcher, holdCalls, jobsPerHost);
            return run;
        }
        catch
        {
            await run.DisposeAsync();
            throw;
        }
    }

    private async Task StartHostAsync(Func<KernelWorkerClusterTests.Call, int, HttpStatusCode> answer, int? jobAttempts, TimeSpan? retryDelay,
        string activity, bool detached, IJobDispatcher? dispatcher, bool holdCalls, int jobsPerHost)
    {
        var token = deadline.Token;
        var settings = new KernelWorkerClusterNode.Settings("host", $"Data Source={Path.Combine(directory.FullName, "runtime.db")};Pooling=False",
            Provider: "Sqlite", KernelDatabase: Path.Combine(directory.FullName, "kernel.db"), HostCapacity: jobsPerHost, JobAttempts: jobAttempts, ServiceRetryDelay: retryDelay);
        Receiver = await KernelWorkerClusterTests.HeldReceiver.StartAsync(() => TimeSpan.Zero, token);
        Receiver.Answer = (call, earlier) => call.Branch == "service" ? answer(call, earlier) : HttpStatusCode.OK;
        if (!holdCalls) Receiver.ReleaseAll();
        await KernelWorkerClusterNode.PublishAsync(settings,
            [KernelWorkerClusterNode.ServiceCall("jobs", Receiver.Address, PersistenceMode.Balanced, activity, detached)], token);
        _app = KernelWorkerClusterNode.Build(settings, dispatcher);
        await Shell.StartAsync(token);
        await _app.StartAsync(token);
        using var http = new HttpClient { BaseAddress = new(_app.Urls.Single()) };
        _run = (await KernelWorkerClusterNode.ExecuteAsync(http, "jobs", token)).WorkflowExecutionId!;
    }

    internal async Task<(ActorStatus Status, string? Fault)> WaitForEndAsync()
    {
        await using var scope = await _app!.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(KernelWorkerClusterNode.Scope);
        var runs = scope.ServiceProvider.GetRequiredService<KernelRuns>();
        while (true)
        {
            // The run has no row before its first turn.
            if ((await runs.GetAsync(new(_run), deadline.Token)).Run is { View.Header: { EndedAt: not null } header } run)
                return (header.Status, run.Run.SubStatus);
            await Task.Delay(20, deadline.Token);
        }
    }

    /// <summary>Waits until the failed job waits for its next attempt.</summary>
    internal async Task WaitForRetryAsync()
    {
        await using var connection = new SqliteConnection($"Data Source={Path.Combine(directory.FullName, "kernel.db")};Pooling=False;Mode=ReadOnly");
        await connection.OpenAsync(deadline.Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM elsa_engine_worker_assignment WHERE FailedAttempts = 1 AND AvailableAt IS NOT NULL)";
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
