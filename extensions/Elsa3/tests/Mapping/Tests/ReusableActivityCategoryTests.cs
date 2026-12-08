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

    [Fact]
    public async Task The_category_comes_from_the_first_version_like_the_display_name()
    {
        var mutation = await ApplyAsync([Reusable("lookup-v1", 1, "Acme orders"), Reusable("lookup-v2", 2, "Acme lookups")], "lookup-v2");

        Assert.Equal("Acme orders", Assert.Single(mutation.Activities).Definition.Category);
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
