using System.Diagnostics;
using System.Net;
using CShells.Lifecycle;
using Elsa.Api.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Foundation.Hosting.Tests;

/// <summary>A stopping host divides its shutdown timeout, so a slow request leaves its shells time to stop.</summary>
public sealed class HostStopTimesTests : IAsyncLifetime
{
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(6);
    private readonly TaskCompletionSource _received = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ShellWork _shellWork = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = ShutdownTimeout);
        builder.Services.AddSingleton(_shellWork);
        builder.Services.AddShellTerminator<ShellWork>(LifecyclePhase.Default, 0);
        builder.Configuration["CShells:Shells:Default:Name"] = "Default";
        builder.AddFoundationNuplane();
        builder.AddFoundationShellHosting();
        _app = builder.Build();
        _app.MapGet("/quick", async () =>
        {
            _received.SetResult();
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            return "done";
        });
        _app.MapGet("/slow", async (HttpContext context) =>
        {
            _received.SetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });
        _app.MapGet("/deaf", async (IShellRegistry shells) =>
        {
            await using var usesShell = shells.GetActive("Default")!.BeginScope();
            _received.SetResult();
            await Task.Delay(ShutdownTimeout * 2);
        });
        _app.MapGet("/live-feed", async (HttpContext context) =>
        {
            using var live = context.CreateLiveStreamSource();
            await context.Response.StartAsync();
            _received.SetResult();
            await Task.Delay(Timeout.Infinite, live.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        });
        await _app.StartAsync();
        await _app.Services.GetRequiredService<IShellRegistry>().GetOrActivateAsync("Default");
        _client = new() { BaseAddress = new(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task A_request_in_progress_gets_its_answer()
    {
        var answer = _client.GetAsync("/quick");
        await _received.Task;
        await _app.StopAsync();

        Assert.Equal(HttpStatusCode.OK, (await answer).StatusCode);
    }

    [Fact]
    public async Task A_live_feed_ends_at_once()
    {
        var answer = _client.GetAsync("/live-feed");
        await _received.Task;
        var began = Stopwatch.GetTimestamp();
        await _app.StopAsync();

        Assert.Equal(HttpStatusCode.OK, (await answer).StatusCode);
        Assert.True(Stopwatch.GetElapsedTime(began) < ShutdownTimeout / 3);
    }

    [Theory]
    [InlineData("/slow")]
    [InlineData("/deaf")]
    public async Task A_shell_ends_its_work_although_a_request_goes_on(string path)
    {
        var answer = _client.GetAsync(path);
        await _received.Task;
        await _app.StopAsync();

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => answer);
        Assert.True(_shellWork.Ended);
    }

    /// <summary>What a shell does when it stops. It takes longer than what a request that uses the whole timeout would leave.</summary>
    private sealed class ShellWork : IShellTerminator
    {
        public bool Ended { get; private set; }

        public async Task TerminateAsync(CancellationToken cancellationToken = default)
        {
            await Task.Delay(ShutdownTimeout / 4, cancellationToken);
            Ended = true;
        }
    }
}
