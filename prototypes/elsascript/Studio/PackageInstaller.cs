using ElsaScript.Hosting.Sqlite;
using System.Text.Json;
using ElsaScript.Hosting;
using ElsaScript.Invoices;

namespace Innovation.Studio;

// The CLI can check a committed workflow contract offline. Only the live host can verify its child artifact.
internal static class PackageInstaller
{
    internal static async Task InstallAsync(string state, string path, string id, string digest)
    {
        var package = WorkflowPackage.Load(path, digest);
        var entry = package.Manifest.Workflows.SingleOrDefault(x => x.Id == id && x.File.EndsWith(".elsa", StringComparison.Ordinal))
            ?? throw new InvalidDataException("Expected a packaged ElsaScript entry.");
        var locks = WorkflowSources.ReadContracts(package.Sources);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = limit.Token;
        await DemoHost.RunAsync(state, factory => LocalElsa.InScope(factory, async services =>
        {
            var scripts = services.GetRequiredService<ScriptDirectory>();
            await scripts.LoadWorkflowsAsync(token);
            foreach (var dependency in entry.Dependencies ?? [])
            {
                var pinned = locks.Single(x => x.Id == dependency.Id);
                var actual = scripts.Contracts.SingleOrDefault(x => x.Id == dependency.Id);
                if (JsonSerializer.Serialize(pinned) != JsonSerializer.Serialize(actual))
                    throw new InvalidOperationException($"Expected the locked publication of {dependency.Id} v{dependency.Version}. Restore it or re-plan.");
            }
            var script = scripts.Compile(package.Sources[entry.File], entry.Entry, entry.Version);
            var expected = (entry.Dependencies ?? []).Select(x => (x.ArtifactId, x.ArtifactHash)).ToHashSet();
            if (!expected.SetEquals(script.Executable.Dependencies.Select(x => (x.ArtifactId, x.ArtifactHash))))
                throw new InvalidDataException("The selected dependencies differ from the release.");
            await scripts.PublishAsync(script, token);
            Console.WriteLine(JsonSerializer.Serialize(new { entry.Id, entry.Version, script.ArtifactId }));
            return true;
        }), token);
    }
}
