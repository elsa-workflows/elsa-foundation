using CShells.Lifecycle;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Hosting;

/// <summary>
/// Divides <see cref="HostOptions.ShutdownTimeout"/> over what a stopping host still has to do. The generic host gives the
/// whole of it to whatever stops first, and that is the web server: one slow request would leave the shells no time to
/// save and hand over their work.
/// </summary>
/// <remarks>
/// Requests in progress get a third, after which their connections are closed. One that ignores that and still uses a shell
/// holds it up for a tenth. The shell then gets half: a third of the total for its jobs, and the rest to save and hand over its work.
/// It stops the server itself, because the host's own stop of it, which follows, waits for a request that ignores its
/// cancellation until the whole timeout is over.
/// </remarks>
internal sealed class HostStopTimes : IDrainPolicy, IStartupFilter, IHostedLifecycleService, IDisposable
{
    private readonly IServer _server;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<HostStopTimes> _logger;
    private readonly TimeSpan _total;
    private readonly CancellationTokenSource _requestsEnd;
    private readonly CancellationTokenRegistration _stopping;

    public HostStopTimes(IOptions<HostOptions> options, IServer server, IHostApplicationLifetime lifetime, ILogger<HostStopTimes> logger)
    {
        _server = server;
        _lifetime = lifetime;
        _total = options.Value.ShutdownTimeout;
        _logger = logger;
        _requestsEnd = new CancellationTokenSource();
        _stopping = lifetime.ApplicationStopping.Register(() => _requestsEnd.CancelAfter(IsUnbounded ? _total : _total / 3));
    }

    /// <summary>What a shell gets to stop, whatever the wait for its requests took.</summary>
    public DrainGracePeriod ShellGrace => IsUnbounded ? DrainGracePeriod.Default : new(_total / 2);

    public bool IsUnbounded => _total == Timeout.InfiniteTimeSpan;

    /// <summary>
    /// How long a shell waits for the requests that use it. They get the whole time when the shell reloads. When the host stops,
    /// they have had theirs.
    /// </summary>
    public TimeSpan? InitialTimeout =>
        IsUnbounded ? null : _lifetime.ApplicationStopping.IsCancellationRequested ? _total / 10 : _total;

    public bool TryExtend(TimeSpan requested, out TimeSpan granted)
    {
        granted = TimeSpan.Zero;
        return false;
    }

    /// <summary>Names each request that is still in progress when the time for requests is over.</summary>
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, following) =>
        {
            await using var end = _requestsEnd.Token.Register(() =>
                _logger.LogWarning("{Method} {Path} was still in progress {Seconds} s after the host began to stop. Its connection is closed.",
                    context.Request.Method, context.Request.Path, (_total / 3).TotalSeconds));
            await following(context);
        });
        next(app);
    };

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        // A host that is stopped from code would announce it only after this, and live feeds end when they hear it.
        _lifetime.StopApplication();
        using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _requestsEnd.Token);
        await _server.StopAsync(end.Token);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose()
    {
        _stopping.Dispose();
        _requestsEnd.Dispose();
    }
}
