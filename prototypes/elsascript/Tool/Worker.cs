using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Elsa.Workflows.Runtime.KernelHost;
using ElsaScript.Hosting.Sqlite;

namespace ElsaScript.Cli;

// One live SQLite shell per workspace. A worker yields to foreground commands, then reopens the same store.
internal sealed class Worker(Project project)
{
    private FileStream? TryLease(string name)
    {
        try { return new FileStream(Path.Join(project.State, name + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }

    private bool Requested()
    {
        using var request = TryLease("foreground");
        return request == null;
    }

    public async Task ForegroundAsync(Func<Task> action, CancellationToken token)
    {
        using var request = TryLease("foreground") ?? throw new InvalidOperationException("Another command or Studio owns this workspace.");
        var start = Stopwatch.StartNew();
        while (true)
        {
            using var lease = TryLease("host");
            if (lease != null) { await action(); return; }
            if (start.Elapsed.TotalSeconds > 45) throw new InvalidOperationException("The local worker has not released this workspace.");
            await Task.Delay(150, token);
        }
    }

    public void Detach()
    {
        // The worker has no inherited terminal pipes. Its result is recorded in the workspace.
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = project.Root,
            ArgumentList = { Assembly.GetExecutingAssembly().Location, "worker", "--background", "--project", project.Root }
        };
        if (project.SingleFile != null)
        {
            start.ArgumentList.Add("--file");
            start.ArgumentList.Add(project.SingleFile);
        }
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Run 'elsascript worker' to resume local work.");
        child.StandardInput.Close();
    }

    public async Task DrainAsync(Execution execution, Output output, CancellationToken token)
    {
        using var owner = TryLease("worker");
        if (owner == null) { output.Print(new { worker = "active" }, "A worker is already active."); return; }
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (Requested()) { await Task.Delay(250, token); continue; }
            using var host = TryLease("host");
            if (host == null) { await Task.Delay(250, token); continue; }
            var idle = false;
            await execution.OpenAsync(async factory =>
            {
                while (!Requested())
                {
                    if (!await LocalElsa.InScope(factory, services => Pending(services, token))) { idle = true; break; }
                    await Task.Delay(350, token);
                }
            }, token);
            if (!idle) continue;
            output.Print(new { worker = "idle", process = Environment.ProcessId }, "Worker idle. All runs are terminal or waiting for a person.");
            return;
        }
    }

    private static async Task<bool> Pending(IServiceProvider services, CancellationToken token)
    {
        var running = new List<JsonElement>();
        await foreach (var (view, _) in services.GetRequiredService<KernelRuns>().ListAsync(null, token))
        {
            if (view.Header.EndedAt != null) continue;
            var report = await LocalElsa.ObserveAsync(services, view.Header.Ref.Id, "show", token);
            if (report.GetProperty("status").GetString() == "Running") running.Add(report);
        }
        // An attached parent can be blocked on a human task in its child.
        var parents = running.Select(r => r.GetProperty("parent").GetString()).ToHashSet();
        return running.Any(r => r.GetProperty("waiting").GetBoolean() ||
            r.GetProperty("tasks").GetArrayLength() == 0 && !parents.Contains(r.GetProperty("run").GetString()));
    }
}
