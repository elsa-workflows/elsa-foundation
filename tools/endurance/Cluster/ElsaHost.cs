using System.Diagnostics;
using System.Globalization;

namespace Elsa.Endurance.Cluster;

/// <summary>One Elsa host: a container with its own connection to PostgreSQL.</summary>
internal sealed class ElsaHost : IAsyncDisposable
{
    // The exit code of a container that did not stop in time and was killed.
    private const int Killed = 137;

    // With the settings that PostgreSQL comes with it takes up to two hours. The test needs the connections back earlier.
    private static readonly TimeSpan SilentSessionsLast = TimeSpan.FromMinutes(10);

    private readonly EnduranceSettings _settings;
    private readonly HostConfiguration _configuration;
    private readonly PostgresServer _postgres;
    private readonly string _container;
    private string _image;
    private Process? _process;
    private int _starts;

    public ElsaHost(string name, EnduranceSettings settings, HostConfiguration configuration, PostgresServer postgres)
    {
        Name = name;
        _settings = settings;
        _image = settings.Image;
        _configuration = configuration;
        _postgres = postgres;
        Database = new DatabaseLink(postgres.Port);
        Address = new Uri($"http://127.0.0.1:{FreePort.Find()}");
        _container = $"elsa-endurance-{Address.Port}";
    }

    public string Name { get; }
    public Uri Address { get; }
    public DatabaseLink Database { get; private set; }

    /// <summary>Whether a load balancer sends requests here. It notices a stopped host, but not one that hangs.</summary>
    public bool IsReady { get; private set; }

    public bool IsRunning => IsReady && !_process!.HasExited;

    /// <summary>
    /// Starts a new container, which has only its host id in common with the one before it, and waits until it can work. A host that doesn't reach
    /// PostgreSQL while it starts has to wait for it: one that ends would be restarted over and over by an orchestrator.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var limit = Stopwatch.StartNew();
        using var client = new HttpClient { BaseAddress = Address, Timeout = TimeSpan.FromSeconds(5) };
        cancellationToken.ThrowIfCancellationRequested();
        Run();
        while (!await IsHealthyAsync(client, cancellationToken))
        {
            if (limit.Elapsed > TimeSpan.FromMinutes(5)) throw new TimeoutException($"{Name} is not ready after five minutes. See the logs in {_settings.Output}.");
            if (_process!.HasExited) throw new TimeoutException($"{Name} never gets ready: it ended while it was starting. See the logs in {_settings.Output}.");
            await Task.Delay(500, cancellationToken);
        }

        IsReady = true;
    }

    /// <summary>Ends the host at once, as a power cut does.</summary>
    public async Task KillAsync()
    {
        IsReady = false;
        await Command.RunAsync("docker", "rm", "--force", _container);
        await _process!.WaitForExitAsync();
    }

    /// <summary>
    /// Ends the host and its network at once, as when the machine loses power. Nothing tells PostgreSQL, so it keeps the sessions of
    /// the host, and what they have locked, until its own network gives up.
    /// </summary>
    public async Task LosePowerAsync()
    {
        var lost = Database;
        lost.Freeze();
        await KillAsync();
        Database = new DatabaseLink(_postgres.Port);
        _ = Task.Delay(SilentSessionsLast).ContinueWith(_ => lost.Dispose(), TaskScheduler.Default);
    }

    /// <summary>Asks the host to stop, as a deployment does. While PostgreSQL hangs, a host can't end its work in time and is killed.</summary>
    public async Task StopAsync()
    {
        IsReady = false;
        var asked = Environment.TickCount64;
        await Command.RunAsync("docker", "stop", "--time", "60", _container);
        await _process!.WaitForExitAsync();
        if (_process.ExitCode == Killed && !_postgres.HungSince(asked)) throw new TimeoutException($"{Name} did not stop within a minute.");
    }

    /// <summary>Replaces the host by one of another image, as a rolling deployment does.</summary>
    public async Task UpgradeAsync(string image, CancellationToken cancellationToken)
    {
        _image = image;
        await StopAsync();
        await StartAsync(cancellationToken);
    }

    /// <summary>
    /// Replaces the shell of the running host, as an administrator does after a change of its settings. While PostgreSQL is away the
    /// new shell can't start, and the old one goes on.
    /// </summary>
    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        var limit = Stopwatch.StartNew();
        using var client = new HttpClient { BaseAddress = Address, Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.Add("X-Elsa-Module-Management-Key", _configuration.ManagementKey);
        while (true)
        {
            using var answer = await client.PostAsync("_module-management/reload", null, cancellationToken);
            if (answer.IsSuccessStatusCode) return;
            if (limit.Elapsed > TimeSpan.FromMinutes(5)) throw new TimeoutException($"{Name} still refuses to reload after five minutes: {await answer.Content.ReadAsStringAsync(cancellationToken)}");
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
        }
    }

    /// <summary>Freezes the host, as a paused virtual machine does. It doesn't notice that time passes.</summary>
    public Task PauseAsync() => Command.RunAsync("docker", "pause", _container);

    public Task ResumeAsync() => Command.RunAsync("docker", "unpause", _container);

    /// <summary>Reads the memory in kB and the number of threads and open files, in that order, or nothing while the host is down or frozen.</summary>
    public async Task<double[]?> MeasureAsync()
    {
        // The first process of the image is an init process, and Elsa is its only child.
        const string script = "cd /proc/$(cat /proc/1/task/1/children) && awk '/^(VmRSS|Threads):/ { print $2 }' status && ls fd | wc -l";
        try { return [.. (await Command.RunAsync("docker", "exec", _container, "sh", "-c", script)).Split('\n').Select(value => double.Parse(value, CultureInfo.InvariantCulture))]; }
        catch (InvalidOperationException) { return null; }
    }

    public async ValueTask DisposeAsync()
    {
        if (_process is not null) await KillAsync();
        Database.Dispose();
    }

    private void Run()
    {
        var elsa = _postgres.ElsaConnection(Database.Port, Name);
        string[] run =
        [
            "docker", "run", "--rm", "--name", _container, "--network", "host",
            "--env-file", _configuration.EnvironmentFile,
            "--env", $"ASPNETCORE_URLS={Address}",
            "--env", $"Elsa__Cluster__Membership__HostId={Name}",
            "--env", $"ConnectionStrings__Elsa={elsa}",
            "--env", $"Elsa__DataProtection__EntityFrameworkCore__ConnectionString={elsa}",
            "--env", $"CShells__Shells__default__Features__WorkflowsRuntimeHosting__ConnectionString={_postgres.EngineConnection(Database.Port, Name)}",
            _image
        ];
        _process = Process.Start(new ProcessStartInfo("sh", ["-c", "log=$0; exec \"$@\" > \"$log\" 2>&1", Path.Combine(_settings.Output, $"{Name}-{++_starts}.log"), .. run]))!;
    }

    private static async Task<bool> IsHealthyAsync(HttpClient client, CancellationToken cancellationToken)
    {
        try
        {
            using var ready = await client.GetAsync("health/ready", cancellationToken);
            return ready.IsSuccessStatusCode;
        }
        catch (Exception notYet) when (notYet is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested) { return false; }
    }
}
