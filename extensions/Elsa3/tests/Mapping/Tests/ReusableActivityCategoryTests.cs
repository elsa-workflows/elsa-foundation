using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Services;
using Elsa3.Mapping.Services;
using Xunit;

namespace Elsa3.Mapping.Tests;

/// <summary>An Elsa 3 workflow's <c>activityCategory</c> becomes the imported activity's category (#6068).</summary>
public sealed class ReusableActivityCategoryTests
{
    [Theory]
    [InlineData("Acme orders", "Acme orders")]
    [InlineData(null, Elsa3ReusableActivityImportMaterializer.DefaultCategory)]
    [InlineData(" ", Elsa3ReusableActivityImportMaterializer.DefaultCategory)]
    public async Task The_imported_activity_takes_the_Elsa3_activity_category(string? category, string expected)
    {
        var reusable = Reusable("lookup-v1", 1, category);

        var mutation = await ApplyAsync([reusable], "lookup-v1");

        Assert.Equal(expected, Assert.Single(mutation.Activities).Definition.Category);
    }

    /// <summary>
    /// The oldest version decides, whichever is published, so a later export with a newer version keeps the
    /// category and the stored activity definition matches the next import.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task The_oldest_version_decides_the_category(bool firstPublished, bool secondPublished)
    {
        var first = Reusable("lookup-v1", 1, "Acme orders");
        var second = Reusable("lookup-v2", 2, "Acme lookups");
        first.IsPublished = firstPublished;
        second.IsPublished = secondPublished;

        var alone = await ApplyAsync([Reusable("lookup-v1", 1, "Acme orders")], "lookup-v1");
        var later = await ApplyAsync([first, second], "lookup-v2");

        Assert.Equal("Acme orders", Assert.Single(alone.Activities).Definition.Category);
        Assert.Equal("Acme orders", Assert.Single(later.Activities).Definition.Category);
        Assert.DoesNotContain(alone.Warnings ?? [], warning => warning.Code == ReusableActivityImportDiagnosticCodes.CategoryFromOldestVersion);
        var notice = Assert.Single(later.Warnings ?? [], warning => warning.Code == ReusableActivityImportDiagnosticCodes.CategoryFromOldestVersion);
        Assert.Equal(Elsa3.Models.Elsa3MigrationDiagnosticSeverity.Info, notice.Severity);
        Assert.Equal("$.options.activityCategory", notice.Path);
        Assert.Equal("lookup-v2", notice.Metadata["SourceVersionId"]);
        Assert.DoesNotContain("Acme", notice.Message + notice.Guidance, StringComparison.Ordinal);
    }

    /// <summary>
    /// The oldest version decides even when it was not usable as an activity, as it decides the display name: the
    /// reusable version's own category is reported.
    /// </summary>
    [Fact]
    public async Task An_oldest_version_that_is_not_reusable_still_decides()
    {
        var plain = ReusableActivityImportFixtures.Workflow("acme.lookup", "lookup-v1", 1, false, Elsa3FlowchartDiagnosticsTests.Write("looked-up"));
        plain.IsPublished = true;

        var mutation = await ApplyAsync([plain, Reusable("lookup-v2", 2, "Acme orders")], "lookup-v2");

        Assert.Equal(Elsa3ReusableActivityImportMaterializer.DefaultCategory, Assert.Single(mutation.Activities).Definition.Category);
        Assert.Single(mutation.Warnings ?? [], warning => warning.Code == ReusableActivityImportDiagnosticCodes.CategoryFromOldestVersion);
    }

    private static Elsa3.Models.Elsa3WorkflowDefinition Reusable(string versionId, int version, string? category)
    {
        var reusable = ReusableActivityImportFixtures.Workflow("acme.lookup", versionId, version, true, Elsa3FlowchartDiagnosticsTests.Write("looked-up"));
        reusable.Options.ActivityCategory = category;
        return reusable;
    }

    private static async Task<ReusableActivityImportMutation> ApplyAsync(Elsa3.Models.Elsa3WorkflowDefinition[] definitions, params string[] selected)
    {
        var collection = ReusableActivityImportFixtures.Collection(definitions);
        var analyzer = new ReusableActivityCollectionAnalyzer();
        var plan = await analyzer.AnalyzeAsync(collection);
        var command = new ReusableActivityImportFixtures.CapturingCommand();
        var importer = new ReusableActivityCollectionImporter(
            analyzer, ReusableActivityImportFixtures.Materializer(Support.RealActivityCatalog.Create()), command, ReusableActivityImportFixtures.Validator());

        await importer.ApplyAsync(new(plan.PlanId, collection, selected));

        return Assert.IsType<ReusableActivityImportMutation>(command.Mutation);
    }
}
