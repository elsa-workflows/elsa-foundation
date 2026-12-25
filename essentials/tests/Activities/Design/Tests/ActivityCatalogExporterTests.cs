using System.Text.Json;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Reconciliation.Json.Services;
using Elsa.Activities.Design.Tests.Fixtures;
using Elsa.Primitives.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Elsa.Activities.Design.Tests;

/// <summary>What Studio downloads is what a host's JSON activity catalog reads.</summary>
public sealed class ActivityCatalogExporterTests
{
    private readonly ReusableActivityLibrary _library = new();

    [Fact]
    public async Task An_exported_version_is_read_back_by_the_JSON_catalog_with_its_published_content()
    {
        _library.Add("greet");

        var entry = Assert.Single(await ExportAndReadAsync("greet"));

        Assert.Equal(("elsa.user.greet", "1.0.0"), (entry.ActivityTypeKey, entry.Version));
        Assert.Equal(("greet name", "Greetings", "greet description"), (entry.DisplayName, entry.Category, entry.Description));
        Assert.Equal(("elsa.activity-graph", "1", "graph-consumer", "2"), (entry.ProviderKey, entry.ProviderSchemaVersion, entry.ConsumerKey, entry.ConsumerSchemaVersion));
        Assert.Equal("greet", Assert.IsType<JsonElement>(entry.Descriptor).GetProperty("graph").GetString());
        var input = Assert.Single(entry.Inputs);
        Assert.Equal(("name", "acme.driver"), (input.ReferenceKey, input.StorageDriverType));
        Assert.Equal("elsa.outcomes", Assert.Single(entry.DesignFacets).Kind);
    }

    [Fact]
    public async Task Every_reusable_activity_it_uses_comes_along_once_and_before_its_user()
    {
        _library.Add("root");
        _library.Add("left");
        _library.Add("right");
        _library.Add("shared");
        _library.Use("root", "left");
        _library.Use("root", "right");
        _library.Use("left", "shared");
        _library.Use("right", "shared");

        var entries = await ExportAndReadAsync("root");

        Assert.Equal(
            ["elsa.user.shared", "elsa.user.left", "elsa.user.right", "elsa.user.root"],
            entries.Select(entry => entry.ActivityTypeKey));
    }

    [Fact]
    public async Task An_activity_from_a_package_is_left_out_because_the_other_host_installs_the_package()
    {
        _library.Add("root");
        _library.Add("packaged", resolution: ActivityDefinitionVersionResolutionKind.AuthorableActivity);
        _library.Use("root", "packaged");

        Assert.Equal("elsa.user.root", Assert.Single(await ExportAndReadAsync("root")).ActivityTypeKey);

        var refused = await Assert.ThrowsAsync<ActivityAuthoringException>(() => ExportAndReadAsync("packaged"));
        Assert.Equal((409, "activity.version.export-packaged"), (refused.StatusCode, refused.ErrorCode));
        Assert.Contains("package", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_revoked_version_is_refused_also_when_another_activity_uses_it()
    {
        _library.Add("root");
        _library.Add("revoked", lifecycle: ActivityDefinitionVersionLifecycle.Revoked);
        _library.Use("root", "revoked");

        var refused = await Assert.ThrowsAsync<ActivityAuthoringException>(() => ExportAndReadAsync("root"));

        Assert.Equal((409, "activity.version.export-revoked"), (refused.StatusCode, refused.ErrorCode));
        Assert.Contains("'elsa.user.revoked' 1.0.0", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_version_and_one_of_another_tenant_are_not_found()
    {
        _library.Add("foreign", tenantId: "tenant-b");

        foreach (var id in new[] { "missing", "foreign" })
        {
            var refused = await Assert.ThrowsAsync<ActivityAuthoringException>(() => ExportAndReadAsync(id));
            Assert.Equal((404, "activity.version.not-found"), (refused.StatusCode, refused.ErrorCode));
        }
    }

    [Fact]
    public async Task A_caller_who_may_not_read_the_content_gets_no_file()
    {
        _library.Add("greet");

        var refused = await Assert.ThrowsAsync<ActivityAuthoringException>(() => ExportAndReadAsync("greet", canReadPayload: false));

        Assert.Equal((403, ActivityErrorCodes.AuthorizationDenied), (refused.StatusCode, refused.ErrorCode));
    }

    /// <summary>Exports, saves the response as a file, and reads the file as a host does.</summary>
    private async Task<IReadOnlyList<ActivityVersionReconciliationModel>> ExportAndReadAsync(string versionId, bool canReadPayload = true)
    {
        var exported = await _library.Exporter(_library.Stores, canReadPayload).ExportAsync(new ExportReusableActivityVersion(versionId), CancellationToken.None);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, exported.GetRawText());
            return new JsonActivityCatalogReader(ReusableActivityLibrary.Serializer, NullLogger<JsonActivityCatalogReader>.Instance).Read(file, CancellationToken.None);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
