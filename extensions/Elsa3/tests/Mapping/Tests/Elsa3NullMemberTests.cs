using System.Text.Json;
using Elsa3.Mapping.Resolution;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;
using static Elsa3.Mapping.Tests.Elsa3FlowchartDiagnosticsTests;
using static Elsa3.Mapping.Tests.Support.Elsa3FlowchartFixtures;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 267 (#3200): a JSON <c>null</c> member converts to what the Elsa 3 runtime ran the activity with, one case per row
/// of the spec's per-member table. Where Elsa 3 ran with null and Elsa 4 accepts null, a typed null; where Elsa 3 ran with
/// a value Elsa 4's default equals, no binding; where they differ, Elsa 3's value; otherwise a refusal naming the member.
/// </summary>
public sealed class Elsa3NullMemberTests
{
    private static readonly JsonElement Null = JsonSerializer.SerializeToElement<object?>(null);

    /// <summary>Elsa 3's deliberate null: an input holding a literal null.</summary>
    private static readonly JsonElement LiteralNull =
        JsonSerializer.SerializeToElement(new { typeName = "String", expression = new { type = "Literal", value = (string?)null } });

    [Theory]
    [InlineData("Elsa.RunJavaScript", "possibleOutcomes", "possibleOutcomes", "script=return 1;")]
    [InlineData("Elsa.Fault", "message", "message", "")]
    [InlineData("Elsa.HttpEndpoint", "supportedMethods", "SupportedMethods", "path=/orders")]
    [InlineData("Elsa.HttpEndpoint", "policy", "Policy", "path=/orders")]
    [InlineData("Elsa.HttpEndpoint", "requestTimeout", "RequestTimeout", "path=/orders")]
    [InlineData("Elsa.HttpEndpoint", "requestSizeLimit", "RequestSizeLimit", "path=/orders")]
    [InlineData("Elsa.SendHttpRequest", "content", "Content", "url=https://example.org")]
    [InlineData("Elsa.SendHttpRequest", "contentType", "ContentType", "url=https://example.org")]
    [InlineData("Elsa.FlowSendHttpRequest", "content", "Content", "url=https://example.org")]
    [InlineData("Elsa.FlowSendHttpRequest", "contentType", "ContentType", "url=https://example.org")]
    [InlineData("Elsa.WriteHttpResponse", "content", "Body", "")]
    [InlineData("Elsa.WriteHttpResponse", "contentType", "ContentType", "")]
    [InlineData("Elsa.PublishEvent", "correlationId", "CorrelationId", "eventName=order-placed")]
    [InlineData("Elsa.PublishEvent", "payload", "Payload", "eventName=order-placed")]
    [InlineData("Elsa.DispatchWorkflow", "correlationId", "CorrelationId", "workflowDefinitionId=child")]
    [InlineData("Elsa.DispatchWorkflow", "input", "Inputs", "workflowDefinitionId=child")]
    [InlineData("Elsa.ExecuteWorkflow", "correlationId", "CorrelationId", "workflowDefinitionId=child")]
    [InlineData("Elsa.ExecuteWorkflow", "input", "Inputs", "workflowDefinitionId=child")]
    public async Task A_null_that_Elsa_3_ran_as_null_is_a_typed_null(string type, string member, string elsa4Key, string others)
    {
        var node = await ConvertAsync(type, member, Null, others);

        var input = Input(node, elsa4Key);
        Assert.Null(input.Value.Value);
        Assert.Equal("Literal", input.Value.ExpressionType);
    }

    [Theory]
    [InlineData("Elsa.If", "condition", "Condition", "")]
    [InlineData("Elsa.While", "condition", "Condition", "")]
    [InlineData("Elsa.FlowDecision", "condition", "Condition", "")]
    [InlineData("Elsa.For", "start", "Start", "")]
    [InlineData("Elsa.For", "end", "End", "")]
    [InlineData("Elsa.HttpEndpoint", "authorize", "Authorize", "path=/orders")]
    [InlineData("Elsa.SendHttpRequest", "method", "Method", "url=https://example.org")]
    [InlineData("Elsa.FlowSendHttpRequest", "method", "Method", "url=https://example.org")]
    [InlineData("Elsa.WriteHttpResponse", "statusCode", "StatusCode", "")]
    [InlineData("Elsa.PublishEvent", "isLocalEvent", "IsLocalEvent", "eventName=order-placed")]
    [InlineData("Elsa.DispatchWorkflow", "waitForCompletion", "WaitForCompletion", "workflowDefinitionId=child")]
    public async Task A_null_that_Elsa_3_ran_as_Elsa_4s_default_gets_no_binding(string type, string member, string elsa4Key, string others)
    {
        var node = await ConvertAsync(type, member, Null, others);

        Assert.DoesNotContain(node.Inputs, input => input.ReferenceKey == elsa4Key);
    }

    [Theory]
    [InlineData("Elsa.For", "outerBoundInclusive", "EndInclusive", "", "true")]
    [InlineData("Elsa.Delay", "timeSpan", "Duration", "", "00:01:00")]
    [InlineData("Elsa.Timer", "interval", "Interval", "+start", "00:01:00")]
    [InlineData("Elsa.WriteLine", "text", "text", "", "")]
    [InlineData("Elsa.Fault", "code", "code", "", "0")]
    [InlineData("Elsa.Fault", "category", "category", "", "General")]
    [InlineData("Elsa.Fault", "faultType", "faultType", "", "System")]
    [InlineData("Elsa.FlowSendHttpRequest", "expectedStatusCodes", "ExpectedStatusCodes", "url=https://example.org", "[200]")]
    [InlineData("Elsa.Correlate", "correlationId", Elsa3IntrinsicContracts.ValueKey, "", "")]
    [InlineData("Elsa.SetName", "value", Elsa3IntrinsicContracts.ValueKey, "", "")]
    public async Task A_null_that_Elsa_3_ran_with_another_value_than_Elsa_4s_default_gets_that_value(
        string type, string member, string elsa4Key, string others, string expected)
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Root(type, member, Null, others)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(expected, Text(Input(Node(result.Value!.State, "subject"), elsa4Key)));
        // Elsa 3's value is reproduced, so there is nothing to warn about (FR-007).
        Assert.DoesNotContain(result.Diagnostics, diagnostic =>
            diagnostic.Severity == Elsa3MigrationDiagnosticSeverity.Warning && diagnostic.Path.EndsWith($".{member}", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Elsa.For", "step", "")]
    [InlineData("Elsa.ForEach", "items", "")]
    [InlineData("Elsa.SendHttpRequest", "requestHeaders", "url=https://example.org")]
    [InlineData("Elsa.FlowSendHttpRequest", "requestHeaders", "url=https://example.org")]
    [InlineData("Elsa.WriteHttpResponse", "responseHeaders", "")]
    [InlineData("Elsa.SendHttpRequest", "contentType", "url=https://example.org;content=hello")]
    [InlineData("Elsa.FlowSendHttpRequest", "contentType", "url=https://example.org;content=hello")]
    // Elsa 3 checked only that the content was not null, so "{}" is content it did not send either.
    [InlineData("Elsa.SendHttpRequest", "contentType", "url=https://example.org;content={}")]
    [InlineData("Elsa.Cron", "cronExpression", "+start")]
    [InlineData("Elsa.RunJavaScript", "script", "")]
    [InlineData("Elsa.HttpEndpoint", "path", "")]
    [InlineData("Elsa.SendHttpRequest", "url", "")]
    [InlineData("Elsa.FlowSendHttpRequest", "url", "")]
    [InlineData("Elsa.Event", "eventName", "")]
    [InlineData("Elsa.PublishEvent", "eventName", "")]
    [InlineData("Elsa.DispatchWorkflow", "workflowDefinitionId", "")]
    [InlineData("Elsa.ExecuteWorkflow", "workflowDefinitionId", "")]
    [InlineData("Elsa.SetOutput", "outputName", "outputValue=42")]
    public async Task A_null_that_Elsa_4_cannot_reproduce_is_refused_once_naming_the_member(string type, string member, string others)
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Root(type, member, Null, others)));

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.NullUnconvertible);
        Assert.EndsWith($".{member}", refusal.Path, StringComparison.Ordinal);
        Assert.Contains($"'{member}'", refusal.Message, StringComparison.Ordinal);
        // A Set Output without a name: the report says which names there are to choose from.
        if (type == "Elsa.SetOutput")
            Assert.EndsWith("This workflow declares no outputs, so there is no name to give: declare the output first, or remove the activity.", refusal.Guidance, StringComparison.Ordinal);
        // The refusal fails the node, so the required-input check does not report the same member again.
        Assert.DoesNotContain(result.Diagnostics, diagnostic =>
            diagnostic.Code == Elsa3ActivityDiagnosticCodes.RequiredInputUnbound && diagnostic.Path.EndsWith($".{member}", StringComparison.Ordinal));
    }

    /// <summary>Elsa 3 evaluated an expression without a script to null (#6682), so it converts as a null member does.</summary>
    [Theory]
    [InlineData("Elsa.ForEach", "items", "JavaScript", "", false)]
    [InlineData("Elsa.ForEach", "items", "Liquid", "", false)]
    [InlineData("Elsa.ForEach", "items", "Variable", "", false)]
    [InlineData("Elsa.HttpEndpoint", "path", "JavaScript", "", false)]
    [InlineData("Elsa.HttpEndpoint", "supportedMethods", "JavaScript", "path=orders", true)]
    [InlineData("Elsa.PublishEvent", "eventName", "Liquid", "", false)]
    [InlineData("Elsa.PublishEvent", "correlationId", "JavaScript", "eventName=order-placed", true)]
    [InlineData("Elsa.WriteHttpResponse", "content", "JavaScript", "", true)]
    [InlineData("Elsa.WriteHttpResponse", "contentType", "JavaScript", "", true)]
    [InlineData("Elsa.WriteLine", "text", "JavaScript", "", true)]
    [InlineData("Elsa.DispatchWorkflow", "input", "JavaScript", "workflowDefinitionId=acme-credit-check", true)]
    [InlineData("Elsa.DispatchWorkflow", "workflowDefinitionId", "JavaScript", "", false)]
    [InlineData("Elsa.BulkDispatchWorkflows", "workflowDefinitionId", "JavaScript", "", false)]
    public async Task An_expression_without_a_script_is_a_null(string type, string member, string syntax, string others, bool converts)
    {
        foreach (var expression in new object[] { new { type = syntax }, new { type = syntax, value = (string?)null }, new { type = syntax, value = "" }, new { type = syntax, value = " " } })
        {
            var value = JsonSerializer.SerializeToElement(new { typeName = "Object", expression });

            var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Root(type, member, value, others)));

            Assert.True(converts == result.Succeeded, $"{value}: {Describe(result.Diagnostics)}");
            if (!converts)
                Assert.EndsWith($".{member}", Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError).Path, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_set_output_without_a_name_lists_the_outputs_the_workflow_declares()
    {
        var source = ConversionServices.Definition(Root("Elsa.SetOutput", "outputName", Null, "outputValue=42"));
        source.Outputs = [new Elsa3WorkflowArgumentDefinition { Name = "AcmeVerdict", Type = "Object" }, new Elsa3WorkflowArgumentDefinition { Name = "AcmeTotal", Type = "Object" }];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), source);

        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.NullUnconvertible);
        Assert.Contains("The value is the name of one of the outputs this workflow declares: 'AcmeVerdict', 'AcmeTotal'.", refusal.Guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Elsa.Correlate", "correlationId")]
    [InlineData("Elsa.SetName", "value")]
    public async Task A_blank_intrinsic_value_is_not_null_and_stays_refused(string type, string member)
    {
        // Only a null becomes the empty string Elsa 4 reads as clearing; a blank literal keeps its own rule (#3281).
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Root(type, member, Literal(""), "")));

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.RequiredInputUnbound);
    }

    [Fact]
    public async Task A_null_ExecuteWorkflow_wait_keeps_spec_236s_mapping()
    {
        // Elsa 3 ran a null WaitForCompletion as false (run the child inline until it completes or goes idle); spec 1245
        // FR-008 converts ExecuteWorkflow to a Dispatch that always waits, and its behaviour warning says Elsa 4 also waits
        // for a child that suspends.
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(),
            ConversionServices.Definition(Root("Elsa.ExecuteWorkflow", "waitForCompletion", Null, "workflowDefinitionId=child")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("true", Text(Input(Node(result.Value!.State, "subject"), "WaitForCompletion")));
        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.ExecuteWorkflowDurable);
        Assert.Contains("Elsa 4 waits until the child has finished", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_null_output_is_captured_by_nothing()
    {
        var node = await ConvertAsync("Elsa.RunJavaScript", "result", Null, "script=return 1;");

        Assert.Empty(node.Outputs);
    }

    [Fact]
    public async Task A_null_member_of_an_activity_resolved_by_name_gets_no_binding()
    {
        // A verbatim Elsa 4 catalog key binds members by name; Elsa 4's own default applies, as a reusable's did in Elsa 3.
        var catalog = RealActivityCatalog.CreateWith(typeof(RetryOrderActivity).Assembly);
        var result = await ConversionServices.ConvertAsync(catalog, ConversionServices.Definition(Root("Acme.RetryOrder", "note", Null, "")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(Node(result.Value!.State, "subject").Inputs, input => input.ReferenceKey == "Note");
        // The Elsa 4 input declares no default, so there is nothing that could differ from Elsa 3.
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.NullTakesElsa4Default);
    }

    /// <summary>
    /// #3293: by name, the converter cannot see the default Elsa 3's own activity ran a null with. Where the Elsa 4 input
    /// declares one, it converts with a warning that names the Elsa 4 default and how to keep Elsa 3's value.
    /// </summary>
    [Theory]
    [InlineData("Acme.RetryOrder", "retries", "Retries", "3")]
    public async Task A_null_member_resolved_by_name_whose_Elsa_4_input_has_a_default_warns_how_to_keep_Elsa_3s_value(
        string type, string member, string elsa4Key, string elsa4Default)
    {
        var catalog = RealActivityCatalog.CreateWith(typeof(RetryOrderActivity).Assembly);

        var result = await ConversionServices.ConvertAsync(catalog, ConversionServices.Definition(Root(type, member, Null, "")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(Node(result.Value!.State, "subject").Inputs, input => input.ReferenceKey == elsa4Key);
        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.NullTakesElsa4Default);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, warning.Severity);
        Assert.EndsWith($".{member}", warning.Path, StringComparison.Ordinal);
        Assert.Contains($"'{elsa4Default}'", warning.Message, StringComparison.Ordinal);
        Assert.Contains($"set '{member}' to that value in the Elsa 3 workflow", warning.Guidance, StringComparison.Ordinal);
        Assert.Contains($"set input '{elsa4Key}' on the converted activity", warning.Guidance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_null_member_resolved_by_name_whose_Elsa_4_input_has_no_default_converts_silently()
    {
        var catalog = RealActivityCatalog.CreateWith(typeof(RetryOrderActivity).Assembly);

        var result = await ConversionServices.ConvertAsync(catalog, ConversionServices.Definition(Root("Acme.RetryOrder", "note", Null, "")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.NullTakesElsa4Default);
    }

    [Fact]
    public async Task A_deliberate_null_keeps_the_delivered_table_except_the_named_declared_default_amendment()
    {
        var script = Input(await ConvertAsync("Elsa.RunJavaScript", "possibleOutcomes", LiteralNull, "script=return 1;"), "possibleOutcomes");
        var delay = Input(await ConvertAsync("Elsa.Delay", "timeSpan", LiteralNull, ""), "Duration");

        Assert.Null(script.Value.Value);
        Assert.Equal("Literal", script.Value.ExpressionType);
        Assert.Equal("00:00:00", Text(delay));
    }

    [Fact]
    public async Task A_null_FlowSendHttpRequest_status_list_keeps_Elsa_3s_200_and_unmatched_connections()
    {
        var chart = Flowchart("root",
            Activity("call", "Elsa.FlowSendHttpRequest", ("url", Literal("https://example.org")), ("expectedStatusCodes", Null)),
            Write("ok"),
            Write("other"));
        chart.Connections = [Connect("call", "200", "ok"), Connect("call", "Unmatched status code", "other")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var connections = Connections(result.Value!.State.RootActivity!);
        Assert.Contains("call:200->ok", connections);
        Assert.Contains("call:Unmatched status code->other", connections);
    }

    private static async Task<Elsa.Workflows.Design.Core.Models.ActivityNode> ConvertAsync(string type, string member, JsonElement value, string others)
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Root(type, member, value, others)));
        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        return Node(result.Value!.State, "subject");
    }

    /// <summary>
    /// A sequence holding the activity under test, <c>subject</c>, with <paramref name="member"/> set to
    /// <paramref name="value"/>. <paramref name="others"/> lists the other members as <c>name=literal</c>, separated by
    /// <c>;</c>; <c>+start</c> marks a start trigger.
    /// </summary>
    private static Elsa3Activity Root(string type, string member, JsonElement value, string others)
    {
        var parts = others.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var properties = parts
            .Where(part => part != "+start")
            .Select(part => part.Split('=', 2))
            .Select(pair => (pair[0], Literal(pair[1])))
            .Append((member, value))
            .ToArray();
        var subject = Activity("subject", type, properties);
        if (parts.Contains("+start"))
            subject.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };
        return Sequence("root", subject);
    }
}
