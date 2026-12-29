using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Elsa.Activities.Design.Tests.Fixtures;

/// <summary>A base for activities that the catalog describes and nothing runs.</summary>
public abstract class CatalogActivity : Activity<ActivityUnit>
{
    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        throw new InvalidOperationException("The catalog cannot execute an activity.");
}

/// <summary>Has no version of its own, so it takes the version of its assembly, and no key on its inputs.</summary>
[Activity("Fixture.Unversioned")]
public sealed class UnversionedActivity : CatalogActivity
{
    [ActivityInput]
    [Required]
    public string Message { get; set; } = null!;
}

[Activity("Fixture.Versioned"), Version("3.0.0")]
public sealed class VersionedActivity : CatalogActivity;

[Version("4.0.0")]
public abstract class VersionedBase : CatalogActivity;

/// <summary>A version belongs to the class that declares it, like the key.</summary>
[Activity("Fixture.DerivedFromVersioned")]
public sealed class DerivedFromVersionedActivity : VersionedBase;

[Activity("Fixture.Hidden", IsDiscoverable = false)]
public sealed class HiddenActivity : CatalogActivity;

[Activity("Fixture.Required")]
public sealed class RequiredInputsActivity : CatalogActivity
{
    [ActivityInput]
    public required string Message { get; set; }

    [ActivityInput]
    public string? OptionalNote { get; set; }

    [ActivityInput]
    [Required]
    public string? RequiredNullableNote { get; set; }

    [ActivityInput]
    public int? OptionalCount { get; set; }
}

public abstract class DeclaredInputBase : CatalogActivity
{
    [Required]
    [ActivityInput(Order = 42, Category = "Advanced", DefaultValue = "inherited-default", DefaultSyntax = "Literal")]
    public virtual string Inherited { get; set; } = null!;

    [ActivityInput(Options = ["base-a", "base-b"])]
    public virtual string InheritedChoice { get; set; } = null!;

    [ActivityInput]
    [ActivityInputOption("Base", 1)]
    public virtual int ReplacedChoice { get; set; }
}

[Activity("Fixture.OverriddenInputs")]
public sealed class OverriddenInputsActivity : DeclaredInputBase
{
    public override string Inherited { get; set; } = null!;

    public override string InheritedChoice { get; set; } = null!;

    [ActivityInputOption("Derived first", 2)]
    [ActivityInputOption("Derived second", 3)]
    public override int ReplacedChoice { get; set; }
}

public enum FixtureMode { Off, On, Auto }

public sealed class FixturePayload
{
    public string Name { get; set; } = string.Empty;
}

[Activity("Fixture.ComplexInputs")]
public sealed class ComplexInputsActivity : CatalogActivity
{
    [ActivityInput(Order = 20, Tier = InputTier.Optional)]
    public FixturePayload Payload { get; set; } = null!;

    [ActivityInput(Order = 10, Category = "Simple", DefaultValue = "Auto", DefaultSyntax = "Literal", Tier = InputTier.Essential)]
    public FixtureMode Mode { get; set; }

    [ActivityInput(Order = 30)]
    public string Label { get; set; } = null!;

    [ActivityInput(Order = 40, DefaultValue = "1", DefaultSyntax = "Literal", Tier = InputTier.Setting)]
    public int Count { get; set; }
}

/// <summary>Declares each default as the text of the JSON value it stands for.</summary>
[Activity("Fixture.Defaults")]
public sealed class DefaultsActivity : CatalogActivity
{
    [ActivityInput(DefaultValue = "true")] public bool? Enabled { get; set; }
    [ActivityInput(DefaultValue = "7")] public int? Count { get; set; }
    [ActivityInput(DefaultValue = "2.5")] public double? Multiplier { get; set; }
    [ActivityInput(DefaultValue = "{}")] public JsonElement Element { get; set; }
    [ActivityInput(DefaultValue = "{\"a\":1}")] public JsonElement? NullableElement { get; set; }
    [ActivityInput(DefaultValue = "[1,2]")] public JsonNode? Node { get; set; }
    [ActivityInput(DefaultValue = "[\"GET\"]")] public ICollection<string>? Methods { get; set; }
    [ActivityInput(DefaultValue = "[1,2]")] public int[]? Numbers { get; set; }

    // A string input keeps its text, and text that is not JSON stays text.
    [ActivityInput(DefaultValue = "{}")] public string Text { get; set; } = null!;
    [ActivityInput(DefaultValue = "not json")] public JsonElement NotJson { get; set; }
}

public sealed record NamedResult(
    [property: Output] int ResponseStatusCode,
    [property: Output(Key = "length", Path = "length")] int Length);

[Activity("Fixture.Names")]
public sealed class ActivityWithDerivedNames : Activity<NamedResult>
{
    [ActivityInput]
    public int[] ExpectedStatusCodes { get; set; } = [];

    [ActivityInput(Key = "contentType", DisplayName = "Custom Label", Description = "A hand-authored description.")]
    public string ContentType { get; set; } = null!;

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) => throw new NotSupportedException();
}

[Activity("Fixture.DeclaredNames")]
[DisplayName("Send invoice"), Category("Billing"), Description("Sends an invoice.")]
public sealed class ActivityWithDeclaredNames : CatalogActivity;

[Activity("Fixture.Options")]
public sealed class OptionsActivity : CatalogActivity
{
    [ActivityInput(UIHint = "dropdown", Options = ["red", "green"])]
    public string Color { get; set; } = null!;

    [ActivityInput]
    [ActivityInputOption("Low", 1)]
    [ActivityInputOption("High", 10)]
    public int Priority { get; set; }

    [ActivityInput]
    [ActivityInputOption("Automatic", FixtureMode.Auto)]
    [ActivityInputOption("Disabled", FixtureMode.Off)]
    public FixtureMode Mode { get; set; }

    [ActivityInput]
    [ActivityInputOption("Enabled", true)]
    [ActivityInputOption("Disabled", false)]
    public bool? Enabled { get; set; }

    [ActivityInput]
    [ActivityInputOption("Smallest", -9007199254740991L)]
    [ActivityInputOption("Largest", 9007199254740991L)]
    public long Boundary { get; set; }

    [ActivityInput(Options = ["GET", "POST"])]
    public ICollection<string> Methods { get; set; } = [];

    [ActivityInput(OptionsProvider = "fixture.fields", OptionsProviderDependencies = ["entity"])]
    public string Field { get; set; } = null!;

    [ActivityInput(Key = "entity")]
    public string Entity { get; set; } = null!;
}

[ActivityOutcome("Done")]
[ActivityOutcome("BaseOutcome")]
public abstract class OutcomeBase : CatalogActivity;

[Activity("Fixture.Outcomes")]
[ActivityOutcome("DerivedOutcome")]
public sealed class OutcomesActivity : OutcomeBase;

[Activity("Fixture.Sensitivity")]
public sealed class SensitivityActivity : CatalogActivity
{
    [ActivityInput(IsSensitive = true)] public string? Note { get; set; }
    [ActivityInput(IsCredential = true)] public string? ApiKey { get; set; }
    [ActivityInput] public string? Label { get; set; }
}

[Activity("Fixture.Presentation", Icon = "asset:Acme.Slack/icons/slack.svg")]
[ActivityPalette(ContainerModes = ["bpmn"], SlotIds = ["Bpmn.Activities"], AncestorActivityTypes = ["Acme.Owner"],
    ResourceKinds = ["activity-definition-graph"], Description = "Use in a BPMN scope.")]
[ReplacesActivityType("Acme.SendInvoice")]
[ReplacesActivityType(" Acme.Legacy.SendInvoice ")]
[ReplacesActivityType("Acme.SendInvoice")]
public class PresentationActivity : CatalogActivity;

/// <summary>Neither the icon nor the replaced types of the base belong to this activity.</summary>
[Activity("Fixture.DerivedPresentation")]
public sealed class DerivedPresentationActivity : PresentationActivity;

[Activity("Fixture.InvalidIcon", Icon = "asset:../secrets/key.svg")]
public sealed class InvalidIconActivity : CatalogActivity;
