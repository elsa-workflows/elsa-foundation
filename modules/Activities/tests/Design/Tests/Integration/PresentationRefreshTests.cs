using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Serialization.Core;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Activities.Design.Tests.Integration;

/// <summary>
/// Another build of an activity version may show it differently, but its contract stays. So a host with another label starts and
/// the catalog keeps the wording of the newest build, while a host with another contract is refused.
/// </summary>
public sealed class PresentationRefreshTests
{
    private static readonly ActivityDescriptor Invoice = new("Acme.Invoice", "1.2.0", ActivityKind.Leaf,
        [new("format", "String", Required: false) { UIHint = "singleline", DefaultValue = Json("pdf"), DefaultSyntax = "Literal" }],
        [new("invoiceId", "String", "invoiceId")], ["Done"],
        [new("body", "One", "Body", "Body")], new("acme.invoice", "1"), false, SideEffectProfile.ReplaySafe, false, false, null,
        new("Invoice", "Billing", Icon: "Receipt"));

    public static TheoryData<string, ActivityDescriptor> OtherPresentations => new()
    {
        { "input label", WithInput(input => input with { DisplayName = "Format" }) },
        { "input help text", WithInput(input => input with { Description = "The file format." }) },
        { "input category", WithInput(input => input with { Category = "Advanced" }) },
        { "input order", WithInput(input => input with { Order = 5 }) },
        { "input tier", WithInput(input => input with { Tier = InputTier.Optional }) },
        { "editor", WithInput(input => input with { UIHint = ActivityInputUIHints.ComboBox }) },
        { "options", WithInput(input => input with { Options = [new("PDF", Json("pdf"))] }) },
        { "options provider", WithInput(input => input with { OptionsProvider = "formats", OptionsProviderDependencies = ["invoiceId"] }) },
        { "credential names", WithInput(input => input with { CredentialKeys = ["Authorization"] }) },
        { "output label", Invoice with { Outputs = [Invoice.Outputs[0] with { DisplayName = "Number", Description = "The number." }] } },
        { "slot label", Invoice with { Slots = [Invoice.Slots[0] with { DisplayName = "Lines" }] } },
        { "icon and palette", Invoice with { Presentation = Invoice.Presentation with { Icon = "Mail", Palette = new(["bpmn"], [], [], []) } } },
        { "activity name", Invoice with { Presentation = new("Create invoice", "Sales", "Creates an invoice.", "Receipt") } },
        { "build metadata", Invoice with { Version = "1.2.0+another-commit" } },
    };

    public static TheoryData<string, ActivityDescriptor> OtherContracts => new()
    {
        { "input type", WithInput(input => input with { Type = "Object" }) },
        { "required input", WithInput(input => input with { Required = true }) },
        { "input default", WithInput(input => input with { DefaultValue = Json("html") }) },
        { "syntax of the default", WithInput(input => input with { DefaultSyntax = "JavaScript" }) },
        { "secret input", WithInput(input => input with { IsSensitive = true }) },
        { "password box", WithInput(input => input with { UIHint = "password" }) },
        { "new input", Invoice with { Inputs = [.. Invoice.Inputs, new("culture", "String", Required: false)] } },
        { "output type", Invoice with { Outputs = [Invoice.Outputs[0] with { Type = "Int32" }] } },
        { "outcome", Invoice with { Outcomes = ["Done", "Failed"] } },
        { "slot", Invoice with { Slots = [Invoice.Slots[0] with { Cardinality = "Many" }] } },
        { "side effects", Invoice with { SideEffects = SideEffectProfile.External } },
        { "trigger", Invoice with { IsTrigger = true } },
    };

    [Theory]
    [MemberData(nameof(OtherPresentations))]
    public async Task Another_presentation_replaces_the_stored_one(string change, ActivityDescriptor descriptor)
    {
        var store = await StoreAsync(Read(Invoice));
        var hash = Assert.Single(store.Versions).Hash;
        var incoming = Read(descriptor);

        await ReconcileAsync(store, incoming);

        var stored = Assert.Single(store.Versions);
        Assert.Equal(hash, stored.Hash);
        Assert.True(Same(incoming.Inputs, stored.Inputs) && Same(incoming.Outputs, stored.Outputs) && Same(incoming.DesignFacets, stored.DesignFacets), change);
    }

    [Theory]
    [MemberData(nameof(OtherContracts))]
    public async Task Another_contract_needs_a_new_version(string change, ActivityDescriptor descriptor)
    {
        var store = await StoreAsync(Read(Invoice));

        await Assert.ThrowsAsync<ActivityVersionHashMismatchException>(() => ReconcileAsync(store, Read(descriptor)));

        Assert.True(Same(Read(Invoice).Inputs, Assert.Single(store.Versions).Inputs), change);
    }

    /// <summary>The package of the activity counts first, then Elsa.Activities.Core, which reads its class.</summary>
    [Theory]
    [InlineData("4.0.10", "4.0.10", "4.0.9", "4.0.12", "stored")]
    [InlineData("4.0.10", "4.0.10", "4.0.10", "4.0.9", "stored")]
    [InlineData("4.0.10", "4.0.10", "4.0.10-preview", "4.0.10", "stored")]
    [InlineData("4.0.9", "4.0.10", "4.0.10", "4.0.10", "incoming")]
    [InlineData("4.0.10", "4.0.9", "4.0.10", "4.0.10", "incoming")]
    [InlineData("4.0.0-dev", "4.0.0-dev", "4.0.0-dev", "4.0.0-dev", "incoming")]
    public async Task The_newest_build_wins(string storedPackage, string storedCore, string incomingPackage, string incomingCore, string label)
    {
        var store = await StoreAsync(Labelled("stored", storedPackage, storedCore));

        await ReconcileAsync(store, Labelled("incoming", incomingPackage, incomingCore));

        Assert.Equal(label, Assert.Single(Assert.Single(store.Versions).Inputs).DisplayName);
    }

    [Theory]
    [InlineData("4.0.12", "other")]
    [InlineData("4.0.10", "incoming")]
    public async Task A_host_that_starts_at_the_same_time_is_compared_too(string otherBuild, string label)
    {
        var store = await StoreAsync(Labelled("stored", "4.0.9"));
        store.WrittenByAnotherHost = Assert.Single((await StoreAsync(Labelled("other", otherBuild))).Versions);

        await ReconcileAsync(store, Labelled("incoming", "4.0.11"));

        Assert.Equal(label, Assert.Single(Assert.Single(store.Versions).Inputs).DisplayName);
    }

    private static ActivityVersionReconciliationModel Labelled(string label, params string[] builds) =>
        Read(WithInput(input => input with { DisplayName = label })) with { DesignFacets = [ActivityVersionPresentation.BuildFacet(builds)] };

    private static ActivityDescriptor WithInput(Func<ActivityInputDescriptor, ActivityInputDescriptor> change) =>
        Invoice with { Inputs = [change(Invoice.Inputs[0])] };

    private static ActivityVersionReconciliationModel Read(ActivityDescriptor descriptor) => Assert.Single(
        new ClrActivityReconciliationSource(Options.Create(new ClrReconciliationOptions()), new ActivityRegistry([], [new Source(descriptor)]))
            .Read(CancellationToken.None).Result);

    private static async Task<InMemoryReconcilerHarness.CatalogStore> StoreAsync(ActivityVersionReconciliationModel model)
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();
        await ReconcileAsync(store, model);
        return store;
    }

    private static Task ReconcileAsync(InMemoryReconcilerHarness.CatalogStore store, ActivityVersionReconciliationModel model) =>
        InMemoryReconcilerHarness.BuildReconciler(store, new InMemoryReconcilerHarness.InMemorySource("registry", "CLR", model)).Reconcile(CancellationToken.None);

    private static bool Same<T>(T left, T right) => JsonCanonicalForm.Equals(
        JsonSerializer.SerializeToElement(left, JsonBaseline.Options), JsonSerializer.SerializeToElement(right, JsonBaseline.Options));

    private static JsonElement Json(string value) => JsonSerializer.SerializeToElement(value);

    private sealed class Source(ActivityDescriptor descriptor) : IActivitySource
    {
        public IEnumerable<ActivityRegistration> Activities() =>
            [new(descriptor, (_, _) => throw new InvalidOperationException("Reconciliation cannot execute an activity."))];
    }
}
