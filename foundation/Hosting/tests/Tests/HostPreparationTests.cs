using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Elsa.Foundation.Hosting.Tests;

/// <summary>The host's own services that start with the first shell activation, so a failure of one doesn't end the host.</summary>
public sealed class HostPreparationTests : IAsyncDisposable
{
    private readonly List<string> _calls = [];
    private readonly Recorder _first;
    private readonly Recorder _second;
    private readonly ServiceProvider _services;
    private readonly HostPreparation _preparation;

    public HostPreparationTests()
    {
        _first = new("first", _calls);
        _second = new("second", _calls);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<HostPreparation>();
        services.AddSingleton<IHostedService>(_ => new Recorder("of the host", _calls));
        services.AddHostPreparation(prepared => prepared
            .AddSingleton<IHostedService>(_first)
            .AddSingleton<IHostedService>(_ => _second));
        _services = services.BuildServiceProvider();
        _preparation = _services.GetRequiredService<HostPreparation>();
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    [Fact]
    public void The_host_itself_no_longer_starts_them() =>
        Assert.Equal("of the host", Assert.IsType<Recorder>(Assert.Single(_services.GetServices<IHostedService>())).Name);

    [Fact]
    public async Task A_failed_start_is_tried_again_and_what_started_is_not()
    {
        _second.Failure = new IOException("no database");

        await Assert.ThrowsAsync<IOException>(() => _preparation.EnsurePreparedAsync(default));
        _second.Failure = null;
        await _preparation.EnsurePreparedAsync(default);
        await _preparation.EnsurePreparedAsync(default);

        Assert.Equal(["first start", "second start", "second start"], _calls);
    }

    [Fact]
    public async Task Activations_at_the_same_time_start_each_service_once()
    {
        _first.Hold = new TaskCompletionSource();
        var activations = Enumerable.Range(0, 3).Select(_ => _preparation.EnsurePreparedAsync(default)).ToArray();
        _first.Hold.SetResult();
        await Task.WhenAll(activations);

        Assert.Equal(["first start", "second start"], _calls);
    }

    [Fact]
    public async Task A_service_hears_once_that_the_host_started_also_when_it_starts_later_itself()
    {
        _second.Failure = new IOException("no database");
        await Assert.ThrowsAsync<IOException>(() => _preparation.EnsurePreparedAsync(default));

        await _preparation.StartedAsync(default);
        Assert.Equal(["first start", "second start", "first started"], _calls);

        _second.Failure = null;
        await _preparation.EnsurePreparedAsync(default);
        Assert.Equal(["second start", "second started"], _calls[3..]);
    }

    [Fact]
    public async Task Only_what_started_is_stopped_in_reverse_order()
    {
        await _preparation.EnsurePreparedAsync(default);
        _calls.Clear();

        await _preparation.StoppingAsync(default);
        await _preparation.StopAsync(default);
        await _preparation.StoppedAsync(default);

        Assert.Equal(["second stopping", "first stopping", "second stop", "first stop", "second stopped", "first stopped"], _calls);
    }

    [Fact]
    public async Task What_never_started_is_not_stopped()
    {
        await _preparation.StoppingAsync(default);
        await _preparation.StopAsync(default);
        await _preparation.StoppedAsync(default);

        Assert.Empty(_calls);
    }

    [Fact]
    public async Task A_background_service_outlives_the_activation_that_started_it()
    {
        var worker = new Worker();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<HostPreparation>();
        services.AddHostPreparation(prepared => prepared.AddSingleton<IHostedService>(worker));
        await using var provider = services.BuildServiceProvider();
        var preparation = provider.GetRequiredService<HostPreparation>();
        using var activation = new CancellationTokenSource();
        await preparation.EnsurePreparedAsync(activation.Token);
        await worker.Running.Task;

        await activation.CancelAsync();
        Assert.False(worker.Stopping.IsCancellationRequested);

        await preparation.StopAsync(default);
        Assert.True(worker.Stopping.IsCancellationRequested);
    }

    private sealed class Worker : BackgroundService
    {
        public TaskCompletionSource Running { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Stopping { get; private set; }

        protected override Task ExecuteAsync(CancellationToken stoppingToken)
        {
            Stopping = stoppingToken;
            Running.SetResult();
            return Task.Delay(Timeout.Infinite, stoppingToken);
        }
    }

    private sealed class Recorder(string name, List<string> calls) : IHostedLifecycleService
    {
        public string Name => name;
        public Exception? Failure { get; set; }
        public TaskCompletionSource? Hold { get; set; }

        public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            calls.Add($"{name} start");
            if (Hold is { } hold)
                await hold.Task;
            if (Failure is { } failure)
                throw failure;
        }

        public Task StartedAsync(CancellationToken cancellationToken) => Record("started");
        public Task StoppingAsync(CancellationToken cancellationToken) => Record("stopping");
        public Task StopAsync(CancellationToken cancellationToken) => Record("stop");
        public Task StoppedAsync(CancellationToken cancellationToken) => Record("stopped");

        private Task Record(string call)
        {
            calls.Add($"{name} {call}");
            return Task.CompletedTask;
        }
    }
}
