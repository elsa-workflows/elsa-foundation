using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Elsa.PacedCalls.Cluster.ProviderTests;

/// <summary>Runs a <see cref="PacedCallsHost"/>, which the test can stop or kill.</summary>
internal sealed class HostProcess : IDisposable
{
    internal const string ReadyLine = "ready ";

    private readonly Process _process;
    private readonly ConcurrentQueue<string> _log = new();
    private readonly TaskCompletionSource<Uri> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private HostProcess(PacedCallsHost.Settings settings)
    {
        Name = settings.Name;
        var start = new ProcessStartInfo("dotnet", [typeof(PacedCallsHost).Assembly.Location, JsonSerializer.Serialize(settings)])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        _process = new() { StartInfo = start };
        _process.OutputDataReceived += (_, line) => Read(line.Data);
        _process.ErrorDataReceived += (_, line) => Read(line.Data);
    }

    internal string Name { get; }
    internal string Log => string.Join('\n', _log);

    internal static HostProcess Start(PacedCallsHost.Settings settings)
    {
        var host = new HostProcess(settings);
        host._process.Start();
        host._process.BeginOutputReadLine();
        host._process.BeginErrorReadLine();
        return host;
    }

    internal async Task WaitUntilReadyAsync(CancellationToken cancellationToken)
    {
        // Also waits for the end of the log, which says why a host didn't start.
        var ended = _process.WaitForExitAsync(cancellationToken);
        if (await Task.WhenAny(_ready.Task, ended) == ended) throw new InvalidOperationException($"Host {Name} did not start.");
        _http.BaseAddress = await _ready.Task;
    }

    internal async Task OrderAsync(Order order, CancellationToken cancellationToken) =>
        (await _http.PostAsJsonAsync("orders", order, cancellationToken)).EnsureSuccessStatusCode();

    internal Task<int> CountCallsAsync(CancellationToken cancellationToken) => _http.GetFromJsonAsync<int>("calls", cancellationToken);

    internal async Task StopAsync(CancellationToken cancellationToken)
    {
        await _process.StandardInput.WriteLineAsync("stop".AsMemory(), cancellationToken);
        await _process.WaitForExitAsync(cancellationToken);
        Assert.Equal(0, _process.ExitCode);
    }

    internal void Kill()
    {
        _process.Kill();
        _process.WaitForExit();
    }

    private void Read(string? line)
    {
        if (line is null) return;
        _log.Enqueue($"{DateTime.UtcNow:HH:mm:ss.fff} {Name}: {line}");
        if (line.StartsWith(ReadyLine, StringComparison.Ordinal)) _ready.TrySetResult(new(line[ReadyLine.Length..]));
    }

    public void Dispose()
    {
        if (!_process.HasExited) Kill();
        _process.Dispose();
        _http.Dispose();
    }
}
