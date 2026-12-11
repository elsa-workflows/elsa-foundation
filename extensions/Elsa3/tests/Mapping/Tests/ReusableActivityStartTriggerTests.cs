using Elsa.Primitives.Models;
using Elsa3.Activities.Design.Import.Contracts;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Services;
using Elsa3.Mapping.ActivityMap;
using Elsa3.Mapping.Resolution;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;
using static Elsa3.Mapping.Tests.Elsa3FlowchartDiagnosticsTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 246 D-6 refuses a reusable workflow that starts from a trigger. Elsa 3 also lets an engineer tick 'Can start
/// workflow' on a non-trigger, where it only picks the flowchart's start node, and conversion keeps that (spec 248); the
/// analyzer asks the classifier which flagged activities are triggers, so only real triggers are refused. A custom type
/// resolves the way conversion resolves it, and one that resolves to nothing is left to conversion's unmapped-type
/// finding, so the definition's other findings are reported too (#6312).
/// </summary>
public sealed class ReusableActivityStartTriggerTests
{
    private readonly ReusableActivityCollectionAnalyzer analyzer = new(new Elsa3ReusableActivityTriggerClassifier(new Elsa3BuiltInActivityMap()));

    [Theory]
    [InlineData("Elsa.WriteLine")]
    [InlineData("Elsa.If")]
    [InlineData("Elsa.Flowchart")]
    public async Task A_flagged_non_trigger_is_not_a_start_trigger(string type)
    {
        var root = ReusableActivityImportFixtures.Leaf("root", "Elsa.Flowchart");
        root.Activities = [ReusableActivityImportFixtures.Leaf("start", type, directStart: true)];
        var reusable = ReusableActivityImportFixtures.Workflow("reusable", "reusable-v1", 1, true, root);

        var plan = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection(reusable));

        var item = Assert.Single(plan.Items);
        Assert.Empty(item.DirectStarts);
        Assert.Empty(item.Diagnostics);
        Assert.True(plan.CanApply);
    }

    [Theory]
    [InlineData("Elsa.HttpEndpoint")]
    [InlineData("Elsa.Timer")]
    [InlineData("Elsa.Event")]
    public async Task A_flagged_trigger_is_refused_without_the_non_trigger_hint(string type)
    {
        var reusable = ReusableActivityImportFixtures.Workflow("reusable", "reusable-v1", 1, true,
            ReusableActivityImportFixtures.Leaf("trigger", type, directStart: true));

        var plan = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection(reusable));

        var diagnostic = Assert.Single(Assert.Single(plan.Items).Diagnostics);
        Assert.Equal(ReusableActivityImportDiagnosticCodes.UnsupportedStartTrigger, diagnostic.Code);
        Assert.DoesNotContain("is not a trigger", diagnostic.Guidance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_flagged_ported_non_trigger_is_the_start_node_and_the_reusable_converts()
    {
        var catalog = RealActivityCatalog.CreateWith(typeof(LookupRecordsActivity).Assembly);
        var reusable = ReusableStartingAt(Activity("start", "Acme.LookupRecords"));

        var plan = await AnalyzeAsync(catalog, reusable);
        var converted = await ConversionServices.ConvertAsync(catalog, reusable, isReusable: true, configure: RegisterTestActivityTypes);

        var item = Assert.Single(plan.Items);
        Assert.Empty(item.DirectStarts);
        Assert.Empty(item.Diagnostics);
        Assert.True(plan.CanApply);
        Assert.True(converted.Succeeded, Describe(converted.Diagnostics));
        Assert.Equal("start", Elsa3FlowchartFixtures.StartNodeId(converted.Value!.State.RootActivity!));
    }

    [Fact]
    public async Task A_flagged_unported_type_gets_its_unmapped_type_finding_and_the_other_findings()
    {
        var catalog = RealActivityCatalog.CreateWith(typeof(LookupRecordsActivity).Assembly);
        // A second unported type stands for the definition's other findings, which the refusal used to hide.
        var reusable = ReusableStartingAt(Activity("start", "Acme.NotPorted"), Activity("other", "Acme.AlsoNotPorted"));

        var plan = await AnalyzeAsync(catalog, reusable);
        var converted = await ConversionServices.ConvertAsync(catalog, reusable, isReusable: true, configure: RegisterTestActivityTypes);

        var item = Assert.Single(plan.Items);
        Assert.Empty(item.DirectStarts);
        Assert.Empty(item.Diagnostics);
        Assert.True(plan.CanApply);
        var unmapped = converted.Diagnostics
            .Where(diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.UnmappedType)
            .Select(diagnostic => diagnostic.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName])
            .Order(StringComparer.Ordinal);
        Assert.Equal(["Acme.AlsoNotPorted", "Acme.NotPorted"], unmapped);
    }

    [Fact]
    public async Task A_flagged_ported_trigger_is_refused_with_the_existing_guidance()
    {
        var catalog = RealActivityCatalog.CreateWith(typeof(RecordReceivedActivity).Assembly);
        var reusable = ReusableActivityImportFixtures.Workflow("reusable", "reusable-v1", 1, true,
            ReusableActivityImportFixtures.Leaf("received", "Acme.RecordReceived", directStart: true));

        var plan = await AnalyzeAsync(catalog, reusable);

        var item = Assert.Single(plan.Items);
        Assert.Single(item.DirectStarts);
        var diagnostic = Assert.Single(item.Diagnostics);
        Assert.Equal(ReusableActivityImportDiagnosticCodes.UnsupportedStartTrigger, diagnostic.Code);
        Assert.Equal("Move the trigger into its own Elsa 3 workflow that calls the reusable workflow, then re-export the collection.", diagnostic.Guidance);
        Assert.False(plan.CanApply);
    }

    [Theory]
    [InlineData("Acme.LookupRecords", null)]
    [InlineData("Acme.NotPorted", Elsa3ActivityDiagnosticCodes.UnmappedType)]
    [InlineData("Acme.RecordReceived", Elsa3ActivityDiagnosticCodes.GraphStartTriggerMisplaced)]
    public async Task A_second_flagged_custom_activity_something_leads_into_is_a_misplaced_start_trigger_only_when_it_is_a_trigger(
        string type, string? expectedCode)
    {
        var catalog = RealActivityCatalog.CreateWith(typeof(LookupRecordsActivity).Assembly);
        var second = Activity("second", type);
        second.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };
        var reusable = ReusableStartingAt(Activity("start", "Acme.LookupRecords"));
        reusable.Root.Activities!.Add(second);
        reusable.Root.Connections!.Add(Connect("next", "Done", "second"));

        var converted = await ConversionServices.ConvertAsync(catalog, reusable, isReusable: true, configure: RegisterTestActivityTypes);

        var codes = converted.Diagnostics.Where(diagnostic => diagnostic.IsError).Select(diagnostic => diagnostic.Code).ToArray();
        if (expectedCode is null)
            Assert.True(converted.Succeeded, Describe(converted.Diagnostics));
        else
            Assert.Equal([expectedCode], codes);
    }

    [Fact]
    public async Task A_second_flagged_call_to_a_sibling_reusable_something_leads_into_is_not_a_start_trigger()
    {
        var catalog = RealActivityCatalog.CreateWith(typeof(LookupRecordsActivity).Assembly);
        var call = Activity("call", "Acme.SiblingReusable");
        call.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };
        var reusable = ReusableStartingAt(Activity("start", "Acme.LookupRecords"));
        reusable.Root.Activities!.Add(call);
        reusable.Root.Connections!.Add(Connect("next", "Done", "call"));
        // The collection plan rewrites a reusable call to the sibling's exact graph activity version.
        var replacements = new Dictionary<string, Elsa3.Mapping.Mappings.Elsa3ActivityExactReplacement>
        {
            ["call"] = new("sibling-version", [], new HashSet<string>())
        };

        var converted = await ConversionServices.ConvertAsync(catalog, reusable, isReusable: true, configure: RegisterTestActivityTypes,
            replacements: replacements);

        Assert.DoesNotContain(converted.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.GraphStartTriggerMisplaced);
        Assert.True(converted.Succeeded, Describe(converted.Diagnostics));
    }

    [Fact]
    public async Task Without_a_classifier_a_flagged_custom_type_is_refused_and_told_how_to_clear_the_flag()
    {
        var reusable = ReusableActivityImportFixtures.Workflow("reusable", "reusable-v1", 1, true,
            ReusableActivityImportFixtures.Leaf("custom", "Acme.SendInvoice", directStart: true));

        var plan = await new ReusableActivityCollectionAnalyzer().AnalyzeAsync(ReusableActivityImportFixtures.Collection(reusable));

        var diagnostic = Assert.Single(Assert.Single(plan.Items).Diagnostics);
        Assert.Equal(ReusableActivityImportDiagnosticCodes.UnsupportedStartTrigger, diagnostic.Code);
        Assert.Contains("If 'Acme.SendInvoice' is not a trigger, clear 'Can start workflow'", diagnostic.Guidance, StringComparison.Ordinal);
    }

    /// <summary>
    /// A reusable whose flowchart lists a WriteLine first and then <paramref name="start"/>, flagged 'Can start workflow'
    /// and leading into the WriteLine, followed by <paramref name="others"/>.
    /// </summary>
    private static Elsa3WorkflowDefinition ReusableStartingAt(Elsa3Activity start, params Elsa3Activity[] others)
    {
        start.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };
        var chart = Flowchart("root", [Write("next"), start, .. others]);
        chart.Connections = [Connect("start", "Done", "next"), .. others.Select(other => Connect("next", "Done", other.NodeId))];
        return ReusableActivityImportFixtures.Workflow("reusable", "reusable-v1", 1, true, chart);
    }

    /// <summary>Analyzes with the classifier the Elsa3Mapping feature registers, in a scope over <paramref name="catalog"/>.</summary>
    private static async Task<ReusableActivityImportPlan> AnalyzeAsync(RealActivityCatalog catalog, Elsa3WorkflowDefinition reusable)
    {
        await using var provider = ConversionServices.Create(catalog, configure: RegisterTestActivityTypes);
        await using var scope = provider.CreateAsyncScope();
        var classifier = scope.ServiceProvider.GetRequiredService<IReusableActivityTriggerClassifier>();
        return await new ReusableActivityCollectionAnalyzer(classifier).AnalyzeAsync(ReusableActivityImportFixtures.Collection(reusable));
    }

    /// <summary>Registers the test activities' CLR types, as a host registers the activity assemblies it loads.</summary>
    private static void RegisterTestActivityTypes(IServiceCollection services)
    {
        var registry = ConversionServices.TypeRegistry();
        foreach (var type in new[] { typeof(LookupRecordsActivity), typeof(RecordReceivedActivity) })
            registry.RegisterType(type, TypeAliasConvention.CanonicalAlias(type));
        services.AddSingleton(registry);
    }
}
