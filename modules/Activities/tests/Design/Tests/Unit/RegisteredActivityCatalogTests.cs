using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Tests.Fixtures;
using Elsa.Activities.Http.Receiving;
using Elsa.Activities.Http.Sending;
using Elsa.Primitives.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.Design.Tests.Unit;

/// <summary>What the catalog shows of an installed activity.</summary>
public sealed class RegisteredActivityCatalogTests
{
    // Spec 1256 FR-005, FR-006: a Switch ends on one outcome per case, named after its label, and on every matching
    // label in MatchAny mode. The descriptor names the case slot and carries no source, so a reader of outcomes taken from
    // an input's values does not read the slot as an input.
    [Fact]
    public async Task Switch_describes_one_outcome_per_case_label()
    {
        var model = await ReadAsync<Switch.Activities.Switch>();
        var facet = model.DesignFacets.Single(facet => facet.Kind == "elsa.outcomes").Payload;

        Assert.Equal(["Default", "Break"], facet.GetProperty("ports").EnumerateArray().Select(port => port.GetProperty("name").GetString()));
        var dynamicOutcomes = facet.GetProperty("dynamicOutcomes");
        Assert.Equal("labelPerCase", dynamicOutcomes.GetProperty("kind").GetString());
        Assert.Equal("Switch.Case", dynamicOutcomes.GetProperty("slot").GetString());
        Assert.Equal("mode", dynamicOutcomes.GetProperty("modeProperty").GetString());
        Assert.Equal("MatchAny", dynamicOutcomes.GetProperty("everyMatchMode").GetString());
        Assert.False(dynamicOutcomes.TryGetProperty("source", out _));
        var slot = model.DesignFacets.Single(facet => facet.Kind == "elsa.switch.structure").Payload.GetProperty("slots").EnumerateArray()
            .Single(slot => slot.GetProperty("name").GetString() == "Switch.Case");
        Assert.Equal("match", slot.GetProperty("labelProperty").GetString());
    }

    // Spec 1208: RunJavaScript's outcome facet names its script input, so draft validation can read the script, and
    // declares that a completion need not select one of the configured outcomes (it keeps Done) with no catch-all.
    [Fact]
    public async Task RunJavaScript_names_its_script_input_and_keeps_Done_without_a_catch_all()
    {
        var facet = (await ReadAsync<Scripting.Activities.RunJavaScript>()).DesignFacets.Single(facet => facet.Kind == "elsa.outcomes").Payload;

        Assert.Equal("script", facet.GetProperty("scriptInput").GetString());
        var dynamicOutcomes = facet.GetProperty("dynamicOutcomes");
        Assert.Equal(Scripting.Activities.RunJavaScript.PossibleOutcomesInputKey, dynamicOutcomes.GetProperty("source").GetString());
        Assert.False(dynamicOutcomes.GetProperty("selectsOnEveryCompletion").GetBoolean());
        Assert.False(dynamicOutcomes.TryGetProperty("unmatched", out _));
    }

    [Fact]
    public async Task A_class_that_declares_no_version_takes_its_assemblys_without_build_metadata()
    {
        var assembly = typeof(UnversionedActivity).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

        Assert.Equal("3.0.0", (await ReadAsync<VersionedActivity>()).Version);
        Assert.Equal(assembly, (await ReadAsync<UnversionedActivity>()).Version);
        Assert.Equal(assembly, (await ReadAsync<DerivedFromVersionedActivity>()).Version);
    }

    [Fact]
    public async Task An_activity_that_is_not_discoverable_stays_out_of_the_catalog() =>
        Assert.Equal(["Fixture.Versioned"], (await ReadAllAsync(services => services.AddActivity<HiddenActivity>().AddActivity<VersionedActivity>()))
            .Select(model => model.ActivityTypeKey));

    [Fact]
    public async Task A_required_input_can_be_nullable_and_an_optional_one_need_not_be()
    {
        var inputs = await InputsAsync<RequiredInputsActivity>();

        Assert.Equal((true, false), Facts(nameof(RequiredInputsActivity.Message)));     // the C# keyword
        Assert.Equal((false, true), Facts(nameof(RequiredInputsActivity.OptionalNote)));
        Assert.Equal((true, true), Facts(nameof(RequiredInputsActivity.RequiredNullableNote)));
        Assert.Equal((false, true), Facts(nameof(RequiredInputsActivity.OptionalCount)));
        Assert.Equal("Int32?", inputs[nameof(RequiredInputsActivity.OptionalCount)].Type.Alias);

        (bool, bool) Facts(string key) => (inputs[key].IsRequired, inputs[key].IsNullable);
    }

    [Fact]
    public async Task An_overriding_input_keeps_what_its_base_declares_except_the_options_it_declares_itself()
    {
        var inputs = await InputsAsync<OverriddenInputsActivity>();
        var inherited = inputs[nameof(OverriddenInputsActivity.Inherited)];

        Assert.True(inherited.IsRequired);
        Assert.Equal((42, "Advanced", "inherited-default", "Literal"),
            (inherited.Order, inherited.Category, inherited.DefaultValue?.GetString(), inherited.DefaultSyntax));
        AssertOptions(inputs[nameof(OverriddenInputsActivity.InheritedChoice)], ("base-a", "\"base-a\""), ("base-b", "\"base-b\""));
        AssertOptions(inputs[nameof(OverriddenInputsActivity.ReplacedChoice)], ("Derived first", "2"), ("Derived second", "3"));
    }

    [Fact]
    public async Task Input_presentation_and_types_reach_the_catalog()
    {
        var inputs = await InputsAsync<ComplexInputsActivity>();
        var mode = inputs[nameof(ComplexInputsActivity.Mode)];
        var count = inputs[nameof(ComplexInputsActivity.Count)];

        Assert.Equal((10, "Simple", "Auto", ActivityInputTiers.Essential), (mode.Order, mode.Category, mode.DefaultValue?.GetString(), mode.Tier));
        Assert.Equal((40, 1, ActivityInputTiers.Setting), (count.Order, count.DefaultValue?.GetInt32(), count.Tier));
        Assert.Equal((null, ActivityInputTiers.Optional), (inputs[nameof(ComplexInputsActivity.Payload)].Category, inputs[nameof(ComplexInputsActivity.Payload)].Tier));
        Assert.Null(inputs[nameof(ComplexInputsActivity.Label)].Tier);
        Assert.Equal([typeof(FixturePayload).FullName, typeof(FixtureMode).FullName, "String", "Int32"],
            new[] { "Payload", "Mode", "Label", "Count" }.Select(key => inputs[key].Type.Alias));
    }

    [Theory]
    [InlineData(nameof(DefaultsActivity.Enabled), "true")]
    [InlineData(nameof(DefaultsActivity.Count), "7")]
    [InlineData(nameof(DefaultsActivity.Multiplier), "2.5")]
    [InlineData(nameof(DefaultsActivity.Element), "{}")]
    [InlineData(nameof(DefaultsActivity.NullableElement), "{\"a\":1}")]
    [InlineData(nameof(DefaultsActivity.Node), "[1,2]")]
    [InlineData(nameof(DefaultsActivity.Methods), "[\"GET\"]")]
    [InlineData(nameof(DefaultsActivity.Numbers), "[1,2]")]
    [InlineData(nameof(DefaultsActivity.Text), "\"{}\"")]
    [InlineData(nameof(DefaultsActivity.NotJson), "\"not json\"")]
    public async Task A_default_is_the_JSON_value_its_text_spells(string input, string expected) =>
        Assert.Equal(expected, (await InputsAsync<DefaultsActivity>())[input].DefaultValue?.GetRawText());

    [Fact]
    public async Task Names_are_readable_unless_the_activity_declares_them()
    {
        var derived = await ReadAsync<ActivityWithDerivedNames>();
        var declared = await ReadAsync<ActivityWithDeclaredNames>();

        Assert.Equal(("Activity With Derived Names", "Tests", null), (derived.DisplayName, derived.Category, derived.Description));
        Assert.Equal(("Send invoice", "Billing", "Sends an invoice."), (declared.DisplayName, declared.Category, declared.Description));
        Assert.Equal([("ExpectedStatusCodes", "Expected Status Codes", null), ("contentType", "Custom Label", "A hand-authored description.")],
            derived.Inputs.Select(input => (input.ReferenceKey, input.DisplayName, input.Description)));
        Assert.Equal([("ResponseStatusCode", "Response Status Code"), ("length", "Length")],
            derived.Outputs.Select(output => (output.ReferenceKey, output.DisplayName)));
    }

    [Fact]
    public async Task Input_options_reach_the_catalog_as_typed_values()
    {
        var inputs = await InputsAsync<OptionsActivity>();

        Assert.Equal(ActivityInputUIHints.Dropdown, inputs[nameof(OptionsActivity.Color)].UiHint);
        AssertOptions(inputs[nameof(OptionsActivity.Color)], ("red", "\"red\""), ("green", "\"green\""));
        AssertOptions(inputs[nameof(OptionsActivity.Priority)], ("Low", "1"), ("High", "10"));
        AssertOptions(inputs[nameof(OptionsActivity.Mode)], ("Automatic", "\"Auto\""), ("Disabled", "\"Off\""));
        AssertOptions(inputs[nameof(OptionsActivity.Enabled)], ("Enabled", "true"), ("Disabled", "false"));
        AssertOptions(inputs[nameof(OptionsActivity.Boundary)], ("Smallest", "-9007199254740991"), ("Largest", "9007199254740991"));
        AssertOptions(inputs[nameof(OptionsActivity.Methods)], ("GET", "\"GET\""), ("POST", "\"POST\""));
        var provider = inputs[nameof(OptionsActivity.Field)].UISpecifications!.Value.GetProperty("optionsProvider");
        Assert.Equal("fixture.fields", provider.GetProperty("key").GetString());
        Assert.Equal(["entity"], provider.GetProperty("dependsOn").EnumerateArray().Select(key => key.GetString()));
    }

    [Fact]
    public async Task A_credential_is_also_sensitive_and_an_undeclared_input_says_nothing()
    {
        var inputs = await InputsAsync<SensitivityActivity>();

        Assert.Equal((true, null), Flags(nameof(SensitivityActivity.Note)));
        Assert.Equal((true, true), Flags(nameof(SensitivityActivity.ApiKey)));
        Assert.Equal((null, null), Flags(nameof(SensitivityActivity.Label)));

        (bool?, bool?) Flags(string key) => (inputs[key].IsSensitive, inputs[key].IsCredential);
    }

    [Fact]
    public async Task Outcomes_include_those_of_the_base_class()
    {
        Assert.Equal(["BaseOutcome", "DerivedOutcome", "Done"], Facet(await ReadAsync<OutcomesActivity>(), "elsa.outcomes")!.Value
            .GetProperty("ports").EnumerateArray().Select(port => port.GetProperty("name").GetString()!).Order(StringComparer.Ordinal));
        Assert.Null(Facet(await ReadAsync<VersionedActivity>(), "elsa.outcomes"));
    }

    [Fact]
    public async Task Palette_icon_and_replaced_types_reach_the_catalog()
    {
        var model = await ReadAsync<PresentationActivity>();
        var palette = Facet(model, "elsa.activity-palette")!.Value;

        Assert.Equal(("bpmn", "Bpmn.Activities", "Acme.Owner", "activity-definition-graph", "Use in a BPMN scope."),
            (palette.GetProperty("containerModes")[0].GetString(), palette.GetProperty("slotIds")[0].GetString(),
                palette.GetProperty("ancestorActivityTypes")[0].GetString(), palette.GetProperty("resourceKinds")[0].GetString(),
                palette.GetProperty("description").GetString()));
        Assert.Equal("asset:Acme.Slack/icons/slack.svg", ActivityIconName.ReadFromFacets(model.DesignFacets));
        Assert.Equal(["Acme.Legacy.SendInvoice", "Acme.SendInvoice"],
            Facet(model, "elsa.replaced-activity-types")!.Value.GetProperty("typeNames").EnumerateArray().Select(name => name.GetString()));
        Assert.Null(Facet(await ReadAsync<DerivedPresentationActivity>(), "elsa.replaced-activity-types"));
        Assert.Null(ActivityIconName.ReadFromFacets((await ReadAsync<InvalidIconActivity>()).DesignFacets));
    }

    [Fact]
    public async Task HttpEndpoint_offers_its_methods_and_shows_the_engines_defaults()
    {
        var model = await ReadAsync<HttpEndpoint>();
        var inputs = model.Inputs.ToDictionary(input => input.ReferenceKey);
        var methods = inputs[nameof(HttpEndpoint.SupportedMethods)];

        Assert.Equal("Elsa.HttpEndpoint", model.ActivityTypeKey);
        Assert.Equal((ActivityInputUIHints.CheckList, "String", CollectionKind.List), (methods.UiHint, methods.Type.Alias, methods.Type.CollectionKind));
        AssertOptions(methods, ("GET", "\"GET\""), ("POST", "\"POST\""), ("PUT", "\"PUT\""), ("HEAD", "\"HEAD\""), ("DELETE", "\"DELETE\""));
        Assert.Equal("[\"GET\"]", methods.DefaultValue!.Value.GetRawText());
        Assert.Equal("false", inputs[nameof(HttpEndpoint.CanStartWorkflow)].DefaultValue!.Value.GetRawText());
        Assert.Equal([nameof(HttpEndpoint.Path), nameof(HttpEndpoint.ResponseMode), nameof(HttpEndpoint.SupportedMethods)],
            model.Inputs.Where(input => input.Tier == ActivityInputTiers.Essential).Select(input => input.ReferenceKey).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task SendHttpRequest_shows_the_engines_timeout_and_one_outcome_per_expected_status()
    {
        var model = await ReadAsync<SendHttpRequest>();
        var inputs = model.Inputs.ToDictionary(input => input.ReferenceKey);
        var statuses = inputs[nameof(SendHttpRequest.ExpectedStatusCodes)].Type;
        var outcomes = Facet(model, "elsa.outcomes")!.Value;
        var perStatus = outcomes.GetProperty("dynamicOutcomes");

        Assert.Equal(("Int32", CollectionKind.List), (statuses.Alias, statuses.CollectionKind));
        Assert.Equal(TimeSpan.FromSeconds(60), TimeSpan.Parse(inputs[nameof(SendHttpRequest.Timeout)].DefaultValue!.Value.GetString()!, CultureInfo.InvariantCulture));
        Assert.False(inputs[nameof(SendHttpRequest.Connection)].IsRequired);
        Assert.Equal([nameof(SendHttpRequest.Connection), nameof(SendHttpRequest.Content), nameof(SendHttpRequest.Method), nameof(SendHttpRequest.Url)],
            model.Inputs.Where(input => input.Tier == ActivityInputTiers.Essential).Select(input => input.ReferenceKey).Order(StringComparer.Ordinal));
        Assert.Equal(["Done", "Failed", "ResponseTooLarge", "Timeout"],
            outcomes.GetProperty("ports").EnumerateArray().Select(port => port.GetProperty("name").GetString()!).Order(StringComparer.Ordinal));
        Assert.Equal(("valuePerItem", nameof(SendHttpRequest.ExpectedStatusCodes), "Unmatched status code"),
            (perStatus.GetProperty("kind").GetString(), perStatus.GetProperty("source").GetString(), perStatus.GetProperty("unmatched").GetString()));
        Assert.Equal(ValueRepresentation.FormattedContent, model.Outputs.Single(output => output.ReferenceKey == "ResponseBody").SourceRepresentation);
    }

    [Fact]
    public async Task SendHttpRequest_declares_the_headers_that_a_definition_may_not_set()
    {
        var inputs = await InputsAsync<SendHttpRequest>();

        Assert.Equal(["Authorization", "Proxy-Authorization", "Cookie", "X-Api-Key"], inputs[nameof(SendHttpRequest.RequestHeaders)].CredentialKeys);
        Assert.All(inputs.Values.Where(input => input.ReferenceKey != nameof(SendHttpRequest.RequestHeaders)), input => Assert.Null(input.CredentialKeys));
    }

    private static JsonElement? Facet(ActivityVersionReconciliationModel model, string kind) =>
        model.DesignFacets.SingleOrDefault(facet => facet.Kind == kind)?.Payload;

    private static void AssertOptions(InputDefinition input, params (string Label, string Value)[] expected) =>
        Assert.Equal(expected, input.UISpecifications!.Value.GetProperty("options").EnumerateArray()
            .Select(option => (option.GetProperty("label").GetString()!, option.GetProperty("value").GetRawText())));

    private static async Task<Dictionary<string, InputDefinition>> InputsAsync<T>() where T : class, IActivityImplementation =>
        (await ReadAsync<T>()).Inputs.ToDictionary(input => input.ReferenceKey);

    private static async Task<ActivityVersionReconciliationModel> ReadAsync<T>() where T : class, IActivityImplementation =>
        Assert.Single(await ReadAllAsync(services => services.AddActivity<T>()));

    private static async Task<IEnumerable<ActivityVersionReconciliationModel>> ReadAllAsync(Action<IServiceCollection> install)
    {
        await using var catalog = RegisteredCatalog.Create(install);
        return await catalog.Source.Read(CancellationToken.None);
    }
}
