using System.Text.Json.Nodes;
using Elsa.Activities.Design.Core.Contracts;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Elsa3.Activities.Design.Import.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// A reusable imports as its activity only (2026-11-29, Joey; running an activity directly is #6325). When an older
/// version of the same Elsa 3 definition is a regular workflow, that older workflow must not become the definition's
/// live workflow: the newer reusable version supersedes it.
/// </summary>
public sealed class ReusableSupersedesWorkflowTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("elsa3-folder-");

    [Fact]
    public async Task An_older_regular_version_is_superseded_by_a_newer_reusable_version_and_not_published()
    {
        var v1 = JsonNode.Parse(Elsa3ImportHost.Collection("script-done"))!.AsArray().Single()!;
        v1["isLatest"] = false;
        v1["isPublished"] = false;
        var v2 = v1.DeepClone();
        v2["id"] = "script-done-v2";
        v2["version"] = 2;
        v2["isLatest"] = true;
        v2["isPublished"] = true;
        v2["options"] = new JsonObject { ["usableAsActivity"] = true };
        File.WriteAllText(Path.Join(_folder.FullName, "script-done.json"), new JsonArray(v1.DeepClone(), v2).ToJsonString());

        await using var host = await Elsa3ImportHost.StartAsync(reconcileFolder: _folder.FullName);

        Assert.Null(await host.ActivePublicationAsync("script-done"));
        var activityVersion = await host.ReadAsync(services => services.GetRequiredService<IActivityDefinitionLookup>()
            .FindVersion(ReusableActivityImportIdentity.Create("activity-version", "script-done-v2")));
        Assert.NotNull(activityVersion);
        Assert.Contains(host.Warnings.Entries, entry =>
            entry.Contains("1 reusable activities and 0 workflows in place; 0 workflows published by this start; 0 skipped", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        try
        {
            _folder.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Cleaned with the temp folder later.
        }
    }
}
