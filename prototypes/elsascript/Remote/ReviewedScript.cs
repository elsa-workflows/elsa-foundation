using System.Text.Json.Nodes;
using ElsaScript.Hosting;
using ElsaScript.Hosting.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace ElsaScript;

// Shared by Studio and the connected adapter. Recheck a preview against the current scoped
// catalog. Draft installation always takes the reviewed bundle into the isolated shell.
internal static class ReviewedScript
{
    internal static PublishedScript Check(ScriptDirectory scripts, string source, string entry,
        string? localId, string? expectedArtifact, Func<Exception> stale)
    {
        PublishedScript result;
        try
        {
            result = localId == null ? scripts.Compile(source, entry) : scripts.CompileLocal(source, entry, localId);
        }
        catch (ScriptError) when (expectedArtifact != null) { throw stale(); }
        return result.ArtifactId == expectedArtifact ? result : throw stale();
    }

    internal static Task<string> StartAsync(IServiceScopeFactory drafts, WorkflowBundle bundle,
        JsonObject inputs, CancellationToken token) =>
        LocalElsa.InScope(drafts, async services =>
        {
            var isolated = services.GetRequiredService<ScriptDirectory>();
            await isolated.LoadWorkflowsAsync(token);
            return await isolated.StartDraftAsync(bundle, inputs, token);
        });
}
