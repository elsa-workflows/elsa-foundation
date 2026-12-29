using ElsaScript.Hosting.Sqlite;
using ElsaScript.Hosting;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;

namespace ElsaScript.Invoices;

internal static class BundleCommands
{
    internal static async Task ExportAsync(ScriptDirectory scripts, string path, string[] ids, CancellationToken token)
    {
        var bundle = await scripts.ExportAsync(ids, token);
        var bytes = bundle.Encode();
        var digest = WorkflowBundle.Digest(bytes);
        WorkflowBundle.Decode(bytes, digest);
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await target.WriteAsync(bytes, token);
        Print(bundle, digest);
    }

    internal static async Task DeployAsync(string directory, string path, string digest, CancellationToken token)
    {
        var bundle = WorkflowBundle.Decode(await File.ReadAllBytesAsync(path, token), digest);
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new InvalidOperationException("Deploy into a new directory. Existing stores are never replaced.");
        var staging = destination + ".install-" + Guid.NewGuid().ToString("N");
        try
        {
            await DemoHost.RunAsync(staging, factory => LocalElsa.InScope(factory, async services =>
            {
                await services.GetRequiredService<ScriptDirectory>().InstallAsync(bundle, token);
                return true;
            }), token);
            Directory.Move(staging, destination);
            Print(bundle, digest);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    private static void Print(WorkflowBundle bundle, string sha256) =>
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            bundle.Format, sha256, bundle.Roots,
            artifacts = bundle.Artifacts.Select(item => new
            {
                item.Identity.DefinitionId, item.Identity.ArtifactVersion, item.Identity.ArtifactId,
                dependencies = item.Dependencies.Select(d => d.ArtifactId)
            })
        }, JsonSerializerOptions.Web));
}
