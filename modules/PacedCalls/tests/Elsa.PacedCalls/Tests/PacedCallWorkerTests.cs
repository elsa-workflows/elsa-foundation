using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Elsa.Activities;
using Elsa.PacedCalls.Core;
using Elsa.PacedCalls.Persistence.EntityFrameworkCore;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Serialization.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.PacedCalls.Tests;

/// <summary>One host with a real store, and workflows that a test plays.</summary>
public sealed class PacedCallWorkerTests : IAsyncLifetime
{
    private static readonly PersistenceScope Tenant = new("tenant");
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"paced-calls-worker-{Guid.NewGuid():N}.db");
    private readonly Workflows _workflows = new();
    private readonly Endpoint _endpoint = new();
    private readonly Clock _clock = new();
    private ServiceProvider _host = null!;

    public async Task InitializeAsync()
    {
        var services = new ServiceCollection().AddLogging().AddPersistenceCore(Tenant.Value).AddSingleton(Tenant);
        services.AddPacedCallsEntityFrameworkCore("Sqlite", $"Data Source={_path};Pooling=False");
        services.AddSingleton<IWorkflowWaits>(_workflows).AddSingleton<IWorkflowEvents>(_workflows).AddSingleton(_endpoint).AddSingleton<TimeProvider>(_clock);
        services.AddPacedEndpoint<Handler>(new()
        {
            Name = "orders", MaxParallelCalls = 2, CallTimeout = TimeSpan.FromSeconds(1),
            RetryDelay = new(TimeSpan.FromMilliseconds(50), 1, TimeSpan.FromMilliseconds(50))
        });
        services.AddPacedEndpoint<AbleHandler>(new()
        {
            Name = "able", FailuresBeforeClosing = 1, CallTimeout = TimeSpan.FromSeconds(1),
            RetryDelay = new(TimeSpan.FromMilliseconds(50), 1, TimeSpan.FromMilliseconds(50)),
            TestDelay = new(TimeSpan.FromMilliseconds(100), 1, TimeSpan.FromMilliseconds(100))
        });
        new PacedCallsFeature().ConfigureServices(services);
        _host = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = _host.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PacedCallsDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        _endpoint.Release();
        await Worker.StopAsync(CancellationToken.None);
        await _host.DisposeAsync();
        File.Delete(_path);
    }

    [Fact]
    public async Task A_result_reaches_its_workflow_and_the_call_is_removed()
    {
        _endpoint.Answer = call => CallResult.Accepted($"answer to {call.Request}");
        await HandOverAsync("call-1");
        await Worker.StartAsync();

        var result = await _workflows.ResultAsync("call-1");

        Assert.Equal(new PacedCallResult(PacedCallOutcome.Accepted, "answer to {}", null, 1, false), result);
        await UntilAsync(async () => await FindAsync("call-1") is null);
    }

    [Fact]
    public async Task A_result_is_offered_again_until_the_workflow_takes_it()
    {
        _workflows.LosesFirstEvent = true;
        await HandOverAsync("call-1");
        await Worker.StartAsync();

        Assert.Equal(PacedCallOutcome.Accepted, (await _workflows.ResultAsync("call-1")).Outcome);
        Assert.Equal(["call-1"], _endpoint.Sent);
    }

    [Fact]
    public async Task A_failed_call_is_sent_again()
    {
        _endpoint.Answer = call => call.Attempt < 3 ? CallResult.Unavailable("503") : CallResult.Accepted(null);
        await HandOverAsync("call-1");
        await Worker.StartAsync();

        Assert.Equal((PacedCallOutcome.Accepted, 3), ((await _workflows.ResultAsync("call-1")) is var result ? (result.Outcome, result.Attempts) : default));
    }

    [Fact]
    public async Task A_monitoring_tool_sees_what_waits_for_each_endpoint()
    {
        var values = new ConcurrentDictionary<string, double>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, self) =>
        {
            if (instrument.Meter.Name == "Elsa.PacedCalls") self.EnableMeasurementEvents(instrument);
        };
        // Other tests in this process show their endpoints too.
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            if (tags[0].Value is "able") values[instrument.Name] = value;
        });
        listener.Start();
        await HandOverAsync("call-1", "able");
        await HandOverAsync("call-2", "able");
        await using var scope = await _host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Tenant);
        await scope.ServiceProvider.GetRequiredService<IPacedCallBacklog>().PauseAsync("able");

        await Worker.StartAsync();
        await UntilAsync(() =>
        {
            listener.RecordObservableInstruments();
            return Task.FromResult(values.Count == 5);
        });

        Assert.Equal((2, 0, 0, 1), (values["elsa.paced_calls.waiting"], values["elsa.paced_calls.under_way"],
            values["elsa.paced_calls.closed"], values["elsa.paced_calls.paused"]));
        Assert.InRange(values["elsa.paced_calls.oldest_age"], 0.001, 60);

        await Worker.StopAsync(CancellationToken.None);
        values.Clear();
        listener.RecordObservableInstruments();
        Assert.Empty(values);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_call_without_an_answer_ends_as_unknown(bool throws)
    {
        _endpoint.Answer = throws ? _ => throw new IOException("connection reset") : null;
        await HandOverAsync("call-1");
        await Worker.StartAsync();

        Assert.True(await _workflows.ResultAsync("call-1") is { Outcome: PacedCallOutcome.Unknown, MayHaveArrived: true });
        Assert.Equal(["call-1"], _endpoint.Sent);
    }

    [Fact]
    public async Task A_closed_endpoint_gets_no_calls_until_its_health_check_finds_it_up()
    {
        var isDown = true;
        _endpoint.Answer = _ => isDown ? CallResult.Unavailable("503") : CallResult.Accepted(null);
        _endpoint.IsUp = () => _endpoint.Checks switch
        {
            1 => false,
            2 => throw new IOException("connection refused"),
            _ => !(isDown = false)
        };
        await HandOverAsync("call-1", "able");
        await Worker.StartAsync();

        Assert.Equal(2, (await _workflows.ResultAsync("call-1")).Attempts);
        Assert.Equal(3, _endpoint.Checks);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task A_call_that_may_have_arrived_is_sent_again_only_when_the_endpoint_does_not_have_it(bool hasArrived, int sent)
    {
        _endpoint.Answer = call => call.Attempt == 1 ? CallResult.Unknown("no answer") : CallResult.Accepted("sent again");
        _endpoint.Find = () => hasArrived ? CallResult.Accepted("found") : null;
        await HandOverAsync("call-1", "able");
        await Worker.StartAsync();

        Assert.Equal(hasArrived ? "found" : "sent again", (await _workflows.ResultAsync("call-1")).Response);
        Assert.Equal(sent, _endpoint.Sent.Count);
    }

    [Fact]
    public async Task A_call_that_this_host_could_not_send_is_tried_again()
    {
        await HandOverAsync("call-1");
        _workflows.FailsNextLook = true;
        await Worker.StartAsync();

        Assert.True(await _workflows.ResultAsync("call-1") is { Outcome: PacedCallOutcome.Accepted, Attempts: 2, MayHaveArrived: false });
        Assert.Equal(["call-1"], _endpoint.Sent);
    }

    [Fact]
    public async Task A_quick_result_reaches_a_workflow_that_is_still_opening_its_wait()
    {
        await HandOverAsync("call-1");
        _workflows.Open("call-1", WaitState.Opening);
        await Worker.StartAsync();
        await UntilAsync(() => Task.FromResult(!_endpoint.Sent.IsEmpty));

        _workflows.Open("call-1", WaitState.Live);

        await _workflows.ResultAsync("call-1").WaitAsync(PacedCall.HandBackInterval / 2);
    }

    [Fact]
    public async Task Calls_of_an_endpoint_that_is_no_longer_set_up_give_up_at_their_age()
    {
        _workflows.Open("call-1", WaitState.Live);
        await UseStoreAsync(store => store.AddAsync(new("call-1", "run", "call-1", "{}"), new() { Name = "removed", MaxAge = TimeSpan.FromMilliseconds(100) }));
        await Worker.StartAsync();

        Assert.Equal(PacedCallOutcome.GaveUp, (await _workflows.ResultAsync("call-1")).Outcome);
    }

    [Fact]
    public async Task A_call_of_a_workflow_that_ended_is_not_sent()
    {
        await HandOverAsync("call-1");
        _workflows.End("call-1");
        await Worker.StartAsync();

        await UntilAsync(async () => await FindAsync("call-1") is null);
        Assert.Empty(_endpoint.Sent);
    }

    [Fact]
    public async Task A_host_that_was_too_slow_to_send_drops_the_attempt()
    {
        await HandOverAsync("call-1");
        var endpoint = _host.GetRequiredService<PacedEndpoints>().Find("orders")!;
        var call = (await UseStoreAsync(store => store.StartNextAsync(endpoint.Endpoint)))!;

        var askedAt = _clock.GetTimestamp();
        _clock.TimeLostAtEachLook = PacedCall.LatestSend;
        await _host.GetRequiredService<PacedCallSender>().SendAsync(call, endpoint, askedAt);

        Assert.Empty(_endpoint.Sent);
        Assert.Equal((PacedCallStatus.Waiting, false), await FindAsync("call-1") is { } waiting ? (waiting.Status, waiting.MayHaveArrived) : default);
    }

    [Fact]
    public async Task A_call_is_not_sent_when_the_host_stood_still_during_the_lookup()
    {
        await HandOverAsync("call-1", "able");
        var endpoint = _host.GetRequiredService<PacedEndpoints>().Find("able")!;
        await UseStoreAsync(async store => await store.SettleAsync((await store.StartNextAsync(endpoint.Endpoint))!, CallResult.Unknown("no answer"), endpoint.Endpoint with { FailuresBeforeClosing = 2 }));
        PacedCall? call = null;
        await UntilAsync(async () => (call = await UseStoreAsync(store => store.StartNextAsync(endpoint.Endpoint))) is not null);
        _endpoint.Find = () =>
        {
            _clock.TimeLostAtEachLook = endpoint.Endpoint.CallTimeout;
            return null;
        };

        await _host.GetRequiredService<PacedCallSender>().SendAsync(call!, endpoint, _clock.GetTimestamp());

        Assert.Empty(_endpoint.Sent);
    }

    [Fact]
    public async Task A_host_that_was_too_slow_for_its_health_check_leaves_it_to_the_next_turn()
    {
        await HandOverAsync("call-1", "able");
        var endpoint = _host.GetRequiredService<PacedEndpoints>().Find("able")!;
        await UseStoreAsync(async store => await store.SettleAsync((await store.StartNextAsync(endpoint.Endpoint))!, CallResult.Unavailable("503"), endpoint.Endpoint));
        await Task.Delay(endpoint.Endpoint.TestDelay.Maximum * 1.5);
        _clock.TimeLostAtEachLook = PacedCall.LatestSend;

        Assert.False(await UseStoreAsync(store => _host.GetRequiredService<EndpointHealth>().CheckAsync(store, endpoint, CancellationToken.None)));

        Assert.Equal(0, _endpoint.Checks);
        Assert.Null(await UseStoreAsync(store => store.StartHealthCheckAsync(endpoint.Endpoint)));
    }

    [Fact]
    public async Task A_stopping_host_waits_for_the_calls_under_way_and_starts_no_others()
    {
        _endpoint.Answer = null;
        foreach (var id in new[] { "call-1", "call-2", "call-3" }) await HandOverAsync(id);
        await Worker.StartAsync();
        await UntilAsync(() => Task.FromResult(_endpoint.Sent.Count == 2));

        var stopping = Worker.StopAsync(CancellationToken.None);
        Assert.False(stopping.IsCompleted);
        _endpoint.Release();
        await stopping;

        Assert.Equal(2, _endpoint.Sent.Count);
        Assert.Equal(PacedCallStatus.Waiting, (await FindAsync("call-3"))!.Status);
    }

    [Fact]
    public async Task A_call_is_handed_over_only_while_its_workflow_opens_the_wait()
    {
        await using var scope = await _host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Tenant);
        var handOver = scope.ServiceProvider.GetRequiredService<HandOverPacedCall>();

        _workflows.Open("call-1", WaitState.Opening);
        Assert.Equal(HandOverResult.Done, await RunAsync("call-1"));
        Assert.Equal(("call-1", "{}"), await FindAsync("call-1") is { } call ? (call.WaitId, call.Request) : default);

        _workflows.End("call-2");
        Assert.Equal(HandOverResult.Refused, await RunAsync("call-2"));
        Assert.Null(await FindAsync("call-2"));

        ValueTask<HandOverResult> RunAsync(string id) =>
            handOver.RunAsync(new(id, "orders", "{}"), new("run", "submit", id, id, 1), CancellationToken.None);
    }

    private PacedCallWorker Worker => _host.GetRequiredService<PacedCallWorker>();

    [Fact]
    public async Task A_hand_over_ends_when_the_database_neither_answers_nor_cancels()
    {
        _workflows.NeverAnswers = true;
        _clock.Speed = 1000;
        await using var scope = await _host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Tenant);
        var handOver = scope.ServiceProvider.GetRequiredService<HandOverPacedCall>();

        var result = await handOver.RunAsync(new("call-1", "orders", "{}"), new("run", "submit", "call-1", "call-1", 1), CancellationToken.None)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(HandOverResult.TryAgain, result);
    }

    private async Task HandOverAsync(string id, string endpoint = "orders")
    {
        _workflows.Open(id, WaitState.Live);
        await UseStoreAsync(store => store.AddAsync(new(id, "run", id, "{}"), _host.GetRequiredService<PacedEndpoints>().Find(endpoint)!.Endpoint));
    }

    private Task<PacedCall?> FindAsync(string id) => UseStoreAsync(store => store.FindAsync(id));

    private async Task<T> UseStoreAsync<T>(Func<IPacedCallStore, Task<T>> use)
    {
        await using var scope = await _host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Tenant);
        return await use(scope.ServiceProvider.GetRequiredService<IPacedCallStore>());
    }

    private static async Task UntilAsync(Func<Task<bool>> isTrue)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!await isTrue()) await Task.Delay(20, timeout.Token);
    }

    /// <summary>The endpoint of a test. Without an answer it lets the caller wait.</summary>
    private sealed class Endpoint
    {
        private readonly TaskCompletionSource<CallResult> _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<string> Sent { get; } = [];
        public Func<PacedCall, CallResult>? Answer { get; set; } = _ => CallResult.Accepted(null);
        public Func<bool> IsUp { get; set; } = () => true;
        public int Checks { get; set; }
        public Func<CallResult?> Find { get; set; } = () => null;
        public void Release() => _released.TrySetResult(CallResult.Accepted(null));

        public Task<CallResult> SendAsync(PacedCall call)
        {
            Sent.Enqueue(call.Id);
            return Answer is null ? _released.Task : Task.FromResult(Answer(call));
        }
    }

    /// <summary>The real clock, with timers that can run faster, on a host that can stand still each time before it looks at it.</summary>
    private sealed class Clock : TimeProvider
    {
        private long _lost;
        public TimeSpan TimeLostAtEachLook { get; set; }
        public int Speed { get; set; } = 1;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, dueTime > TimeSpan.Zero ? dueTime / Speed : dueTime, period);
        public override long GetTimestamp() =>
            base.GetTimestamp() + Interlocked.Add(ref _lost, (long)(TimeLostAtEachLook.TotalSeconds * TimestampFrequency));
    }

    private sealed class AbleHandler(Endpoint endpoint) : IPacedCallHandler, IPacedHealthCheck, IPacedCallLookup
    {
        public Task<CallResult> SendAsync(PacedCall call, CancellationToken cancellationToken) => endpoint.SendAsync(call);
        public Task<CallResult?> FindAsync(PacedCall call, CancellationToken cancellationToken) => Task.FromResult(endpoint.Find());

        public Task<bool> IsUpAsync(PacedEndpoint paced, CancellationToken cancellationToken)
        {
            endpoint.Checks++;
            return Task.FromResult(endpoint.IsUp());
        }
    }

    private sealed class Handler(Endpoint endpoint) : IPacedCallHandler
    {
        public Task<CallResult> SendAsync(PacedCall call, CancellationToken cancellationToken) => endpoint.SendAsync(call);
    }

    /// <summary>The waits of the workflows, by wait id. An event resumes its wait at once.</summary>
    private sealed class Workflows : IWorkflowWaits, IWorkflowEvents
    {
        private readonly ConcurrentDictionary<string, WaitStatus> _waits = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<PacedCallResult>> _results = new();
        public bool LosesFirstEvent { get; set; }
        public bool FailsNextLook { get; set; }
        public bool NeverAnswers { get; set; }

        public void Open(string waitId, WaitState state) => _waits[waitId] = new(state);
        public void End(string waitId) => _waits[waitId] = new(WaitState.Gone);
        public Task<PacedCallResult> ResultAsync(string callId) => Result(callId).Task.WaitAsync(TimeSpan.FromSeconds(20));

        public ValueTask<WaitStatus> FindAsync(string runId, string waitId, CancellationToken cancellationToken = default)
        {
            if (NeverAnswers) return new(new TaskCompletionSource<WaitStatus>().Task);
            if (!FailsNextLook) return new(_waits[waitId]);
            FailsNextLook = false;
            throw new IOException("connection reset");
        }

        public ValueTask AcknowledgeAsync(string runId, string waitId, string eventId, CancellationToken cancellationToken = default)
        {
            Assert.Equal(eventId, _waits[waitId].EventId);
            End(waitId);
            return default;
        }

        public ValueTask PublishAsync(string key, JsonElement? payload, PublishOptions options, CancellationToken cancellationToken = default)
        {
            if (LosesFirstEvent)
            {
                LosesFirstEvent = false;
                return default;
            }
            Assert.Equal($"paced-call:{options.EventId}", key);
            _waits[options.EventId] = new(WaitState.Resumed, options.EventId);
            Result(options.EventId).TrySetResult(payload!.Value.Deserialize<PacedCallResult>(JsonBaseline.Options)!);
            return default;
        }

        public ValueTask<EventReply> RequestAsync(string key, JsonElement? payload, RequestOptions options, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        private TaskCompletionSource<PacedCallResult> Result(string callId) => _results.GetOrAdd(callId, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
    }
}
