using System.Diagnostics;

namespace Elsa.Endurance.Cluster;

/// <summary>Runs a command line program and waits for it.</summary>
internal static class Command
{
    public static async Task<string> RunAsync(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode == 0
            ? (await output).Trim()
            : throw new InvalidOperationException($"'{program} {string.Join(' ', arguments)}' failed: {(await error).Trim()}");
    }
}
