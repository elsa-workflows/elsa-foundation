using System.Text.Json;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 1254: Elsa 3's <c>Elsa.Log</c> (the Elsa.Logging module) converts to the Elsa 4 Log activity. One test per row
/// of FR-014, and the shape a migrated workflow actually holds: null sinks, null arguments, a script message and script
/// attributes.
/// </summary>
public sealed class Elsa3LogConversionTests
{
    private const string LogKey = "Elsa.Activities.Primitives.Activities.Log";
    private const string LevelType = "Microsoft.Extensions.Logging.LogLevel, Microsoft.Extensions.Logging.Abstractions";

    private static readonly JsonElement Null = JsonSerializer.SerializeToElement<object?>(null);

    private static JsonElement NullLiteral(string typeName) =>
        JsonSerializer.SerializeToElement(new { typeName, expression = new { type = "Literal", value = (string?)null } });

    [Fact]
    public async Task A_step_with_no_inputs_converts_with_the_Elsa_3_defaults()
    {
        var catalog = RealActivityCatalog.Create();

        var result = await ConvertAsync(catalog, Log());

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var node = Node(result.Value!.State, "log");
        Assert.Equal(catalog.VersionIdOf(LogKey), node.ActivityVersionId);
        Assert.Equal("", Text(Input(node, "message")));
        Assert.Equal("Information", Text(Input(node, "level")));
        Assert.Equal("Process", Text(Input(node, "category")));
        Assert.DoesNotContain(node.Inputs, input => input.ReferenceKey is "arguments" or "attributes");
    }

    [Fact]
    public async Task Message_level_and_category_literals_are_carried()
    {
        var result = await ConvertAsync(RealActivityCatalog.Create(), Log(
            ("message", Literal("Acme order received")),
            ("level", Literal("Warning", LevelType)),
            ("category", Literal("Acme.Orders"))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var node = Node(result.Value!.State, "log");
        Assert.Equal("Acme order received", Text(Input(node, "message")));
        Assert.Equal("Warning", Text(Input(node, "level")));
        Assert.Equal("Acme.Orders", Text(Input(node, "category")));
        // The inputs carry over as they are: the one finding is the destination warning every Log step gets.
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.LogArgumentsByName);
        AssertDestinationWarning(result);
    }

    [Fact]
    public async Task The_shape_a_migrated_workflow_holds_converts_with_the_destination_warning_only()
    {
        var result = await ConvertAsync(RealActivityCatalog.Create(), Log(
            ("message", Expression("JavaScript", "return 'Acme order ' + (40 + 2) + ' failed';")),
            ("arguments", Null),
            ("attributes", Expression("JavaScript", "const acmeBase = { AcmeTenant: 'north' }; return { ...acmeBase, AcmeOrderId: 42 };", "ObjectDictionary")),
            ("level", Literal("Error", LevelType)),
            ("category", Literal("Process")),
            ("sinkNames", Null)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var node = Node(result.Value!.State, "log");
        Assert.Contains("'Acme order '", Source(Input(node, "message")), StringComparison.Ordinal);
        Assert.Contains("...acmeBase", Source(Input(node, "attributes")), StringComparison.Ordinal);
        Assert.Equal("Error", Text(Input(node, "level")));
        Assert.Equal("Process", Text(Input(node, "category")));
        // Elsa 3 ran with null arguments; the Elsa 4 input takes the null and writes the message as it is.
        Assert.Null(Input(node, "arguments").Value.Value);
        AssertDestinationWarning(result);
        // Nothing else is reported about the step: no error, and no warning besides the destination.
        Assert.DoesNotContain(result.Diagnostics, diagnostic =>
            diagnostic.Severity != Elsa3MigrationDiagnosticSeverity.Info && diagnostic.Code != Elsa3ActivityDiagnosticCodes.LogDestination);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Arguments_convert_with_the_by_name_warning(bool script)
    {
        var arguments = script
            ? Expression("JavaScript", "return { OrderId: 42 };", "Object")
            : Literal("""{"OrderId":42}""", "Object");

        var result = await ConvertAsync(RealActivityCatalog.Create(), Log(("message", Literal("Acme order {OrderId}")), ("arguments", arguments)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(Node(result.Value!.State, "log").Inputs, input => input.ReferenceKey == "arguments");
        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.LogArgumentsByName);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("by placeholder name", warning.Message, StringComparison.Ordinal);
        Assert.Contains("Before (Elsa 3): message 'Acme order {OrderId}' with arguments { OrderId: 42 } wrote 'Acme order [OrderId, 42]'. After (Elsa 4): 'Acme order 42'.", warning.Guidance, StringComparison.Ordinal);
        Assert.Contains("Check: ", warning.Guidance, StringComparison.Ordinal);
        Assert.Contains("a single number or Boolean a script returns filled nothing in Elsa 3", warning.Guidance, StringComparison.Ordinal);
        AssertDestinationWarning(result);
    }

    [Fact]
    public async Task Arguments_declared_as_another_type_are_outside_the_contract()
    {
        var result = await ConvertAsync(RealActivityCatalog.Create(), Log(("arguments", Expression("JavaScript", "return 42;", "Int32"))));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
    }

    [Fact]
    public async Task Literal_attributes_are_carried()
    {
        var result = await ConvertAsync(RealActivityCatalog.Create(), Log(("attributes", Literal("""{"AcmeTenant":"north"}""", "ObjectDictionary"))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains("AcmeTenant", Text(Input(Node(result.Value!.State, "log"), "attributes")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Level_and_category_expressions_are_carried()
    {
        var result = await ConvertAsync(RealActivityCatalog.Create(), Log(
            ("level", Expression("JavaScript", "return (40 + 2) > 41 ? 'Error' : 'Warning';", LevelType)),
            ("category", Expression("JavaScript", "return 'Acme.' + 'Orders';"))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var node = Node(result.Value!.State, "log");
        Assert.Contains("'Error'", Source(Input(node, "level")), StringComparison.Ordinal);
        Assert.Contains("'Acme.'", Source(Input(node, "category")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("error")]
    [InlineData("4")]
    public async Task A_level_literal_in_another_spelling_is_carried(string level)
    {
        var result = await ConvertAsync(RealActivityCatalog.Create(), Log(("level", Literal(level, LevelType))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.NotNull(Text(Input(Node(result.Value!.State, "log"), "level")));
    }

    [Fact]
    public async Task A_null_level_runs_as_Trace_as_in_Elsa_3()
    {
        var result = await ConvertAsync(RealActivityCatalog.Create(), Log(("level", NullLiteral(LevelType))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("Trace", Text(Input(Node(result.Value!.State, "log"), "level")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_null_message_is_refused_because_Elsa_3_faults_on_it(bool literal)
    {
        var result = await ConvertAsync(RealActivityCatalog.Create(), Log(("message", literal ? NullLiteral("String") : Null)));

        Assert.False(result.Succeeded, "The conversion succeeded.");
        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Severity == Elsa3MigrationDiagnosticSeverity.Error);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.NullUnconvertible, error.Code);
        Assert.Contains("Elsa 3 faults the step on a null message", error.Message, StringComparison.Ordinal);
        Assert.Contains("give 'message' a value on this activity", error.Guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""["AcmeNightlyArchive"]""", false)]
    [InlineData("return ['AcmeNightlyArchive'];", true)]
    public async Task Named_sinks_are_refused_with_what_to_do(string sinks, bool script)
    {
        var value = script ? Expression("JavaScript", sinks, "String[]") : Literal(sinks, "String[]");

        var result = await ConvertAsync(RealActivityCatalog.Create(), Log(("message", Literal("Acme order audited")), ("sinkNames", value)));

        Assert.False(result.Succeeded, "The conversion succeeded.");
        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.RemovedInputBound);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Error, error.Severity);
        Assert.Contains("sinkNames", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Clear the input before converting. What Elsa 3 did: it wrote the entry only to the log sinks named here", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("Elsa 4 has no named sinks", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("Change in Elsa 3: clear Sinks on the step", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("Before: Log 'AcmeAuditOrder' with Sinks 'AcmeAuditFile' and Category 'Process'. After: Log 'AcmeAuditOrder' with no Sinks and Category 'Acme.Audit'.", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("Check: ", error.Guidance, StringComparison.Ordinal);
        // The finding never quotes the step's own sink names (spec 1237 FR-019): the message names the input only.
        Assert.DoesNotContain("AcmeNightlyArchive", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("AcmeNightlyArchive", error.Guidance, StringComparison.Ordinal);
    }

    public static TheoryData<string> EmptySinks => new() { "absent", "json-null", "literal-null", "empty-list" };

    [Theory]
    [MemberData(nameof(EmptySinks))]
    public async Task No_sinks_convert(string shape)
    {
        (string Name, JsonElement Value)[] sinks = shape switch
        {
            "absent" => [],
            "json-null" => [("sinkNames", Null)],
            "literal-null" => [("sinkNames", NullLiteral("String[]"))],
            _ => [("sinkNames", Literal("[]", "String[]"))],
        };

        var result = await ConvertAsync(RealActivityCatalog.Create(), Log([("message", Literal("Acme order received")), .. sinks]));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(Node(result.Value!.State, "log").Inputs, input => input.ReferenceKey.Contains("sink", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("category", "String")]
    [InlineData("arguments", "Object")]
    [InlineData("attributes", "ObjectDictionary")]
    public async Task A_null_input_converts(string member, string typeName)
    {
        var result = await ConvertAsync(RealActivityCatalog.Create(), Log((member, NullLiteral(typeName))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var input = Input(Node(result.Value!.State, "log"), member);
        // A null category is Elsa 3's default; null arguments and attributes stay null, which the Elsa 4 inputs take.
        if (member == "category")
            Assert.Equal("Process", Text(input));
        else
            Assert.Null(input.Value.Value);
    }

    private static void AssertDestinationWarning(Elsa3MigrationResult<Elsa3ConvertedDefinition> result)
    {
        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.LogDestination);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("the host's default log sinks", warning.Message, StringComparison.Ordinal);
        Assert.Contains("under the step's category", warning.Message, StringComparison.Ordinal);
        Assert.Contains("send this step's category", warning.Guidance, StringComparison.Ordinal);
        Assert.Contains("Before: ", warning.Guidance, StringComparison.Ordinal);
        Assert.Contains("add it in Elsa 3 to the step's Attributes as a literal", warning.Guidance, StringComparison.Ordinal);
        Assert.Contains("Check: ", warning.Guidance, StringComparison.Ordinal);
    }

    private static Elsa3Activity Log(params (string Name, JsonElement Value)[] members) =>
        Sequence("root", Activity("log", "Elsa.Log", members));

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(RealActivityCatalog catalog, Elsa3Activity root) =>
        ConversionServices.ConvertAsync(catalog, ConversionServices.Definition(root));
}
