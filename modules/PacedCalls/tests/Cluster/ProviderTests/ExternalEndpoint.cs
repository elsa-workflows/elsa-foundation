using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Elsa.PacedCalls.Cluster.ProviderTests;

/// <summary>
/// An external system, inside the test. It goes on with a call when the caller hangs up, as real systems do. It refuses some
/// orders, and of some it loses the connection after it has done the work.
/// </summary>
internal sealed class ExternalEndpoint : IAsyncDisposable
{
    internal const int MaxParallelCalls = 4;
    internal const int FailuresBeforeClosing = 3;

    /// <summary>Far longer than a host needs for a call, so that only a shared pace keeps three hosts within it.</summary>
    internal static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(500);

    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, bool> _seenIds = new();
    private readonly Lock _lock = new();
    private readonly List<Call> _held = [];
    private TaskCompletionSource? _hold;

    private ExternalEndpoint(WebApplication app, string name, bool recognizesRepeats)
    {
        _app = app;
        Name = name;
        RecognizesRepeats = recognizesRepeats;
    }

    internal string Name { get; }
    internal bool RecognizesRepeats { get; }

    /// <summary>Whether it answers every call with 503.</summary>
    internal volatile bool IsDown;

    internal Uri Address => new(_app.Urls.Single() + "/");

    /// <summary>Every call that came in, also while the endpoint was down.</summary>
    internal ConcurrentQueue<Call> Calls { get; } = new();
    internal ConcurrentQueue<Report> Reports { get; } = new();

    internal static bool Refuses(int order) => order % 10 == 7;
    internal static bool LosesAnswerOf(int order) => order % 10 == 5;

    internal static async Task<ExternalEndpoint> StartAsync(string name, bool recognizesRepeats)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var endpoint = new ExternalEndpoint(builder.Build(), name, recognizesRepeats);
        endpoint._app.MapPost("/orders/{number:int}", endpoint.ReceiveAsync);
        endpoint._app.MapPost("/reports", (Report report) => endpoint.Reports.Enqueue(report));
        await endpoint._app.StartAsync();
        return endpoint;
    }

    private async Task<IResult> ReceiveAsync(int number, HttpContext http)
    {
        var call = new Call(number, http.Request.Headers["Idempotency-Key"].ToString(), http.Request.Headers[PacedCallsHost.HostHeader].ToString(),
            !IsDown, Stopwatch.GetTimestamp());
        Calls.Enqueue(call);
        if (!call.WasTaken) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        Task released;
        lock (_lock)
        {
            if (_hold is not null) _held.Add(call);
            released = _hold?.Task ?? Task.CompletedTask;
        }
        await released;
        if (Refuses(number)) return Results.UnprocessableEntity();
        if (_seenIds.TryAdd(call.Id, true) && LosesAnswerOf(number)) http.Abort();
        return Results.Ok();
    }

    /// <summary>From now on calls get no answer, until <see cref="Release"/>.</summary>
    internal void Hold()
    {
        lock (_lock) _hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal Call[] Held
    {
        get { lock (_lock) return [.. _held]; }
    }

    internal void Release()
    {
        lock (_lock)
        {
            _hold?.SetResult();
            _hold = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Release();
        await _app.DisposeAsync();
    }

    internal sealed record Call(int Order, string Id, string Host, bool WasTaken, long At);
}
