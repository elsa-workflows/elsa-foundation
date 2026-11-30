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
        WriteVersions(reusableV2: true);

        await using var host = await Elsa3ImportHost.StartAsync(reconcileFolder: _folder.FullName);

        Assert.Null(await host.ActivePublicationAsync("script-done"));
        var activityVersion = await host.ReadAsync(services => services.GetRequiredService<IActivityDefinitionLookup>()
            .FindVersion(ReusableActivityImportIdentity.Create("activity-version", "script-done-v2")));
        Assert.NotNull(activityVersion);
        Assert.Contains(host.Warnings.Entries, entry =>
            entry.Contains("1 reusable activities and 0 workflows in place; 0 workflows published by this start; 0 skipped", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_version_an_earlier_start_published_stays_published_and_is_reported_with_a_warning()
    {
        // Start 1 publishes v1, a regular workflow. Start 2 finds v2 usable as an activity: a start never takes back a
        // slot, so v1 stays live, is reported in place, and a warning says to retire it if it should no longer run.
        WriteVersions(reusableV2: null);
        var host = await Elsa3ImportHost.StartAsync(reconcileFolder: _folder.FullName);
        try
        {
            Assert.NotNull(await host.ActivePublicationAsync("script-done"));

            WriteVersions(reusableV2: true);
            host = await host.RestartAsync(_folder.FullName);

            var publication = await host.ActivePublicationAsync("script-done");
            Assert.NotNull(publication);
            Assert.Equal("script-done-v1", publication.Value.Workflow.VersionId);
            Assert.Contains(host.Warnings.Entries, entry =>
                entry.Contains("1 reusable activities and 1 workflows in place; 0 workflows published by this start; 0 skipped", StringComparison.Ordinal));
            Assert.Contains(host.Warnings.Entries, entry =>
                entry.StartsWith("Warning", StringComparison.Ordinal) && entry.Contains("a start never takes back a slot", StringComparison.Ordinal));
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    /// <summary>Writes script-done v1 (a regular workflow) and, unless <paramref name="reusableV2"/> is null, v2.</summary>
    private void WriteVersions(bool? reusableV2)
    {
        var v1 = JsonNode.Parse(Elsa3ImportHost.Collection("script-done"))!.AsArray().Single()!;
        var versions = new JsonArray();
        if (reusableV2 is { } reusable)
        {
            var v2 = v1.DeepClone();
            v2["id"] = "script-done-v2";
            v2["version"] = 2;
            v2["options"] = new JsonObject { ["usableAsActivity"] = reusable };
            v1["isLatest"] = false;
            v1["isPublished"] = false;
            versions.Add(v1.DeepClone());
            versions.Add(v2);
        }
        else
        {
            versions.Add(v1.DeepClone());
        }

        File.WriteAllText(Path.Join(_folder.FullName, "script-done.json"), versions.ToJsonString());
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
