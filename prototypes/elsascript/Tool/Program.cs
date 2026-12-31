using ElsaScript;
using ElsaScript.Cli;
using System.Runtime.InteropServices;
using System.Text.Json;

// Short-lived macOS hosts can block registering native filesystem watchers for app settings.
if (OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("DOTNET_USE_POLLING_FILE_WATCHER") == null)
    Environment.SetEnvironmentVariable("DOTNET_USE_POLLING_FILE_WATCHER", "1");

var json = args.Contains("--json");
var writer = Console.Out;
if (json) Console.SetOut(Console.Error);
using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; shutdown.Cancel(); };
var token = shutdown.Token;
StreamWriter? log = null;
try
{
    var command = Command.Parse(args);
    var output = new Output(json, writer);
    if (command.Name is "help" or "--help" or "-h") { output.Print(new { usage = Command.Usage }, Command.Usage); return 0; }
    if (command.Name == "--version") { output.Print(new { version = "0.15.0-innovation" }, "0.15.0-innovation"); return 0; }
    if (command.Name == "connect" || command.Has("--target"))
        return await ConnectedClient.ExecuteAsync(command, output, token);
    var project = new Project(command);
    if (command.Name == "test") return await new Execution(project, project.Load(), command, output).TestAsync(token);
    if (project.DescribeOrExtract(command, output)) return 0;
    if (!Directory.Exists(project.State))
    {
        Directory.CreateDirectory(project.State);
        File.WriteAllText(Path.Join(project.State, ".gitignore"), "*\n");
    }
    var worker = new Worker(project);
    if (command.Name == "worker")
    {
        var background = command.Has("--background");
        using var hangup = background && !OperatingSystem.IsWindows()
            ? PosixSignalRegistration.Create(PosixSignal.SIGHUP, signal => signal.Cancel = true) : null;
        if (background)
        {
            log = new StreamWriter(new FileStream(Path.Join(project.State, "worker.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                { AutoFlush = true };
            Console.SetOut(log);
            Console.SetError(log);
            output = new Output(true, log);
        }
        await worker.DrainAsync(new Execution(project, project.Load(), command, output), output, token);
        return 0;
    }
    var code = 0;
    using var response = new StringWriter();
    if (json && command.Name != "studio") output = new Output(true, response);
    await worker.ForegroundAsync(async () =>
    {
        await project.PrepareAsync(command, token);
        var execution = new Execution(project, project.Load(), command, output);
        await execution.OpenAsync(factory => execution.ExecuteAsync(factory, token), token);
        code = execution.ExitCode;
    }, token);
    if (command.Has("--detach") && code == 0) worker.Detach();
    if (response.GetStringBuilder().Length > 0) writer.Write(response.ToString());
    return code;
}
catch (OperationCanceledException) when (token.IsCancellationRequested)
{
    if (json) writer.WriteLine("""{"error":"Interrupted. Submitted work may still be pending."}""");
    return 130;
}
catch (Exception error)
{
    if (json) writer.WriteLine(JsonSerializer.Serialize(new { error = error.Message, line = (error as ScriptError)?.At.Line ?? (error as RemoteDiagnostic)?.Line }));
    else Console.Error.WriteLine(error.Message);
    return 2;
}
finally { log?.Dispose(); }
