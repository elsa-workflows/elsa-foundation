using System.Text.Json;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6418: an Elsa 3 Send HTTP Request's <c>Result</c> was the live HTTP response object, which was never persisted and
/// which Elsa 4 has no output for. A capture nothing uses is dropped, as it changed nothing; every use of the variable
/// it was captured into is refused where it is used.
/// </summary>
public sealed class Elsa3HttpResultCaptureTests
{
    private const string Url = "https://api.acme.example/orders";

    private static readonly Elsa3Variable Response = new() { Id = "acme-response", Name = "AcmeResponse", TypeName = "Object" };

    [Theory]
    [InlineData("Elsa.SendHttpRequest")]
    [InlineData("Elsa.FlowSendHttpRequest")]
    public async Task A_capture_nothing_uses_is_dropped(string type)
    {
        var result = await ConvertAsync(Sequence("root", Call(type), Write("'done'")), Response);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
        var call = Node(result.Value!.State, "call");
        Assert.DoesNotContain(call.Outputs, output => output.ReferenceKey.Equals("Result", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("acme-response", JsonSerializer.Serialize(call.Outputs), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_capture_beside_the_outputs_Elsa_4_has_keeps_those()
    {
        var status = new Elsa3Variable { Id = "acme-status", Name = "AcmeStatus", TypeName = "Int32" };
        var call = Activity("call", "Elsa.FlowSendHttpRequest", ("url", Literal(Url, "Uri")),
            ("result", Captured(Response.Id)), ("statusCode", Captured(status.Id, "Int32")));

        var result = await ConvertAsync(Sequence("root", call, Write("getAcmeStatus()")), Response, status);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var output = Assert.Single(Node(result.Value!.State, "call").Outputs);
        Assert.Equal("StatusCode", output.ReferenceKey);
    }

    [Fact]
    public async Task A_capture_into_a_memory_slot_that_is_no_variable_is_dropped()
    {
        var call = Activity("call", "Elsa.FlowSendHttpRequest", ("url", Literal(Url, "Uri")), ("result", Captured("acme-slot")));

        var result = await ConvertAsync(Sequence("root", call));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Empty(Node(result.Value!.State, "call").Outputs);
    }

    [Theory]
    [InlineData("JavaScript", "getAcmeResponse()")]
    [InlineData("JavaScript", "getAcmeResponse().StatusCode")]
    [InlineData("JavaScript", "`Response: ${getAcmeResponse()}`")]
    [InlineData("JavaScript", "getVariable('AcmeResponse')")]
    [InlineData("Liquid", "{{ Variables.AcmeResponse }}")]
    [InlineData("Liquid", "{{ Variables.AcmeResponse.StatusCode }}")]
    public async Task An_expression_that_uses_the_variable_is_refused_where_it_is_used(string language, string read)
    {
        var reader = Activity("node", "Elsa.WriteLine", ("text", Expression(language, read)));

        var result = await ConvertAsync(Sequence("root", Call(), reader), Response);

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
        Assert.Equal("node", error.Metadata["ActivityNodeId"]);
        Assert.Contains("variable 'AcmeResponse', which Send HTTP Request 'call' captured its Result into", error.Message);
        Assert.Contains("capture StatusCode, ParsedContent or ResponseHeaders into variables of their own", error.Guidance);
        // The capture to add as the export writes it, when it is filled, a use on both sides of the request, and a text.
        Assert.Contains("\"statusCode\": { \"typeName\": \"Int32\", \"memoryReference\": { \"id\": \"<the id of variable AcmeStatus>\" } }", error.Guidance);
        Assert.Contains("on a time-out or a failure to connect it set none of them", error.Guidance);
        Assert.Contains("Check also a use that can run before 'call' as well as after it", error.Guidance);
        Assert.Contains("'\"Status \" + getAcmeStatus() + \": \" + JSON.stringify(getAcmeBody())'", error.Guidance);
    }

    [Fact]
    public async Task A_use_before_the_request_is_refused_too()
    {
        var result = await ConvertAsync(Sequence("root", Write("getAcmeResponse()"), Call()), Response);

        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
        Assert.Equal("node", error.Metadata["ActivityNodeId"]);
    }

    [Fact]
    public async Task A_run_javascript_body_that_uses_the_variable_is_refused()
    {
        var script = Activity("node", "Elsa.RunJavaScript", ("script", Literal("return getAcmeResponse().StatusCode;")));

        var result = await ConvertAsync(Sequence("root", Call(), script), Response);

        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
        Assert.Equal("node", error.Metadata["ActivityNodeId"]);
    }

    [Fact]
    public async Task A_script_that_writes_the_variable_is_refused_too()
    {
        var script = Activity("node", "Elsa.RunJavaScript", ("script", Literal("setAcmeResponse(null);")));

        var result = await ConvertAsync(Sequence("root", Call(), script), Response);

        Assert.False(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable && d.Metadata["ActivityNodeId"] == "node");
    }

    // The rewriter reports an accessor it resolves as a call; these forms pass it without a finding of their own.
    [Theory]
    [InlineData("const read = getAcmeResponse; return read();")]
    [InlineData("return [1].map(getAcmeResponse);")]
    [InlineData("return getAcmeResponse.call(null);")]
    public async Task A_script_that_uses_the_generated_accessor_as_a_value_is_refused(string body)
    {
        var script = Activity("node", "Elsa.RunJavaScript", ("script", Literal(body)));

        var result = await ConvertAsync(Sequence("root", Call(), script), Response);

        Assert.False(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(result.Diagnostics, d =>
            d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable && d.Metadata["ActivityNodeId"] == "node" &&
            d.Message.Contains("variable 'AcmeResponse'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("getCorrelationId()")]
    [InlineData("getWorkflowInstanceId()")]
    public async Task An_accessor_that_is_also_an_Elsa_3_built_in_is_refused(string read)
    {
        var name = read[3..^2];
        var held = new Elsa3Variable { Id = "acme-held", Name = name, TypeName = "Object" };
        var call = Activity("call", "Elsa.FlowSendHttpRequest", ("url", Literal(Url, "Uri")), ("result", Captured(held.Id)));

        var result = await ConvertAsync(Sequence("root", call, Write(read)), held);

        Assert.False(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(result.Diagnostics, d =>
            d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable && d.Message.Contains($"variable '{name}'", StringComparison.Ordinal));
    }

    // Routes to a variable that the script conversion does not analyse for any variable.
    [Theory]
    [InlineData("const g = getVariable; return g('AcmeResponse') != null;")]
    [InlineData("return globalThis.getAcmeResponse ? globalThis.getAcmeResponse().StatusCode : 0;")]
    [InlineData("return (function () { return this.getAcmeResponse(); })();")]
    [InlineData("return ['AcmeResponse'].map(getVariable)[0];")]
    [InlineData("const k = 'get' + 'AcmeResponse'; return globalThis[k]();")]
    [InlineData("return (function () { return this['get' + 'AcmeResponse'](); })();")]
    [InlineData("return new Function('return get' + 'AcmeResponse()')();")]
    [InlineData("const e = eval; return e('get' + 'AcmeResponse()');")]
    [InlineData("return (() => 1).constructor('return get' + 'AcmeResponse()')();")]
    [InlineData("const read = get\\u0041cmeResponse; return read();")]
    [InlineData("const read = get\\u{41}cmeResponse; return read();")]
    [InlineData("const read = get\\u{0000041}cmeResponse; return read();")]
    [InlineData("return Reflect.get(globalThis, 'getAcmeResponse')();")]
    [InlineData("return [].map['constructor']('return getAcmeResponse()')();")]
    [InlineData("return ((variables) => variables)(1);")]
    [InlineData("return globalThis['get\\x41cmeResponse']();")]
    [InlineData("var variables; return variables.AcmeResponse != null;")]
    public async Task A_script_that_can_reach_the_variable_indirectly_is_refused(string body)
    {
        var script = Activity("node", "Elsa.RunJavaScript", ("script", Literal(body)));

        var result = await ConvertAsync(Sequence("root", Call(), script), Response);

        Assert.False(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(result.Diagnostics, d =>
            d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable && d.Metadata["ActivityNodeId"] == "node");
    }

    // The conversion wraps this content script in one of its own, whose message quotes the node's name. A word in a
    // name or in a string is no construct of the script.
    [Fact]
    public async Task A_script_the_conversion_wraps_still_converts_beside_a_dropped_capture()
    {
        var echo = Activity("echo", "Elsa.SendHttpRequest", ("url", Literal(Url, "Uri")), ("method", Literal("POST")),
            ("contentType", Literal("text/plain")),
            ("content", Expression("JavaScript", "return 'this Function reads no variables: getAcmeResponse \\u00e9';", "Object")));
        echo.Name = "Call this Acme Function with variables";

        var result = await ConvertAsync(Sequence("root", Call(), echo), Response);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    // Wider than a real read on purpose: where a declaration stood in Elsa 3's global script is not known once the
    // conversion has wrapped the script, so the accessor's name is refused even as a script's own local.
    [Theory]
    [InlineData("return [1].map(function (getAcmeResponse) { return getAcmeResponse + 1; })[0];")]
    [InlineData("return (() => { const getAcmeResponse = () => 1; return getAcmeResponse(); })();")]
    public async Task A_local_of_the_script_with_the_accessors_name_is_refused_too(string body)
    {
        var script = Activity("node", "Elsa.RunJavaScript", ("script", Literal(body)));

        var result = await ConvertAsync(Sequence("root", Call(), script), Response);

        Assert.False(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(result.Diagnostics, d =>
            d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable && d.Metadata["ActivityNodeId"] == "node");
    }

    // The conversion wraps a content script in a function of its own; the author's top-level var is then nested.
    [Fact]
    public async Task A_top_level_declaration_of_the_accessors_name_in_a_wrapped_script_is_refused()
    {
        var echo = Activity("echo", "Elsa.SendHttpRequest", ("url", Literal(Url, "Uri")), ("method", Literal("POST")),
            ("contentType", Literal("application/json")),
            ("content", Expression("JavaScript", "var getAcmeResponse = getAcmeResponse || function () { return null; }; return getAcmeResponse() == null ? 'none' : 'some';", "Object")));

        var result = await ConvertAsync(Sequence("root", Call(), echo), Response);

        Assert.False(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(result.Diagnostics, d =>
            d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable && d.Metadata["ActivityNodeId"] == "echo");
    }

    // Elsa 3 ran a script as a global script, where a top-level var kept the generated accessor of that name; Elsa 4
    // runs it as a function body, where the var is a new local.
    [Theory]
    [InlineData("var getAcmeResponse = getAcmeResponse || function () { return null; }; return getAcmeResponse() == null;")]
    [InlineData("var getAcmeResponse; return getAcmeResponse() != null;")]
    [InlineData("if (true) { var getAcmeResponse; } return getAcmeResponse();")]
    public async Task A_top_level_declaration_of_the_accessors_name_is_refused(string body)
    {
        var script = Activity("node", "Elsa.RunJavaScript", ("script", Literal(body)));

        var result = await ConvertAsync(Sequence("root", Call(), script), Response);

        Assert.False(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(result.Diagnostics, d =>
            d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable && d.Metadata["ActivityNodeId"] == "node");
    }

    [Fact]
    public async Task A_Set_Variable_into_the_variable_nothing_reads_converts()
    {
        var set = Activity("set", "Elsa.SetVariable", ("variable", JsonSerializer.SerializeToElement(new { id = Response.Id, name = Response.Name, typeName = "Object" })),
            ("value", Literal("acme", "Object")));

        var result = await ConvertAsync(Sequence("root", Call(), set), Response);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    [Fact]
    public async Task A_comment_that_names_the_accessor_is_no_use()
    {
        var script = Activity("node", "Elsa.RunJavaScript", ("script", Literal("// getAcmeResponse() used to be read here; this is gone\nreturn 1;")));

        var result = await ConvertAsync(Sequence("root", Call(), script), Response);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    [Fact]
    public async Task A_direct_literal_getVariable_of_another_variable_still_converts()
    {
        var other = new Elsa3Variable { Id = "acme-other", Name = "AcmeOther", TypeName = "String" };

        var result = await ConvertAsync(Sequence("root", Call(), Write("getVariable('AcmeOther')")), Response, other);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    [Fact]
    public async Task An_indirect_construct_without_a_Result_capture_is_left_to_the_script_conversion()
    {
        var call = Activity("call", "Elsa.FlowSendHttpRequest", ("url", Literal(Url, "Uri")));
        var script = Activity("node", "Elsa.RunJavaScript", ("script", Literal("return [1].map(function () { return typeof this; })[0];")));

        var result = await ConvertAsync(Sequence("root", call, script), Response);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
    }

    [Fact]
    public async Task An_accessor_of_a_variable_with_a_non_ASCII_name_used_as_a_value_is_refused()
    {
        var held = new Elsa3Variable { Id = "acme-held", Name = "AcmeRéponse", TypeName = "Object" };
        var call = Activity("call", "Elsa.FlowSendHttpRequest", ("url", Literal(Url, "Uri")), ("result", Captured(held.Id)));
        var script = Activity("node", "Elsa.RunJavaScript", ("script", Literal("const read = getAcmeRéponse; return read();")));

        var result = await ConvertAsync(Sequence("root", call, script), held);

        Assert.False(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(result.Diagnostics, d =>
            d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable && d.Message.Contains("variable 'AcmeRéponse'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_longer_identifier_that_starts_with_the_accessor_name_is_no_use()
    {
        var script = Activity("node", "Elsa.RunJavaScript", ("script", Literal("const getAcmeResponseTime = () => 1; return getAcmeResponseTime();")));

        var result = await ConvertAsync(Sequence("root", Call(), script), Response);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    [Fact]
    public async Task A_direct_binding_of_the_variable_is_refused()
    {
        var publish = Activity("node", "Elsa.PublishEvent", ("eventName", Literal("e")), ("payload", Captured(Response.Id)));

        var result = await ConvertAsync(Sequence("root", Call(), publish), Response);

        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
        Assert.Equal("node", error.Metadata["ActivityNodeId"]);
        Assert.Contains("variable 'AcmeResponse'", error.Message);
    }

    [Fact]
    public async Task A_variable_expression_of_the_variable_is_refused()
    {
        var payload = JsonSerializer.SerializeToElement(new
        {
            typeName = "Object",
            expression = new { type = "Variable", value = new { id = Response.Id, name = Response.Name, typeName = "Object" } }
        });
        var publish = Activity("node", "Elsa.PublishEvent", ("eventName", Literal("e")), ("payload", payload));

        var result = await ConvertAsync(Sequence("root", Call(), publish), Response);

        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
        Assert.Equal("node", error.Metadata["ActivityNodeId"]);
    }

    [Fact]
    public async Task A_direct_binding_of_a_memory_slot_that_is_no_variable_is_refused()
    {
        var call = Activity("call", "Elsa.FlowSendHttpRequest", ("url", Literal(Url, "Uri")), ("result", Captured("acme-slot")));
        var publish = Activity("node", "Elsa.PublishEvent", ("eventName", Literal("e")), ("payload", Captured("acme-slot")));

        var result = await ConvertAsync(Sequence("root", call, publish));

        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
        Assert.Contains("memory slot 'acme-slot'", error.Message);
    }

    [Fact]
    public async Task A_computed_read_is_refused_and_names_the_variable()
    {
        var name = new Elsa3Variable { Id = "name", Name = "Name", TypeName = "String" };

        var result = await ConvertAsync(Sequence("root", Call(), Write("getVariable(getName())")), Response, name);

        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
        Assert.Contains("by a computed name, and 'AcmeResponse' is captured from a Send HTTP Request's Result", error.Message);
    }

    [Fact]
    public async Task A_computed_read_without_a_Result_capture_still_converts()
    {
        var name = new Elsa3Variable { Id = "name", Name = "Name", TypeName = "String" };
        var call = Activity("call", "Elsa.FlowSendHttpRequest", ("url", Literal(Url, "Uri")));

        var result = await ConvertAsync(Sequence("root", call, Write("getVariable(getName())")), Response, name);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    [Fact]
    public async Task A_capture_into_a_container_variable_stays_refused_at_the_capture()
    {
        var container = Sequence("scope", Activity("call", "Elsa.FlowSendHttpRequest", ("url", Literal(Url, "Uri")), ("result", Captured("local"))));
        container.AdditionalProperties["variables"] = JsonSerializer.SerializeToElement(new[] { new { id = "local", name = "local", typeName = "Object" } });

        var result = await ConvertAsync(Sequence("root", container));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
        Assert.Equal("call", error.Metadata["ActivityNodeId"]);
        Assert.Contains("capture the outputs StatusCode, ParsedContent or ResponseHeaders", error.Guidance);
    }

    [Fact]
    public async Task Two_requests_capturing_into_one_variable_nothing_uses_are_both_dropped()
    {
        var second = Activity("second", "Elsa.SendHttpRequest", ("url", Literal(Url, "Uri")), ("result", Captured(Response.Id)));

        var result = await ConvertAsync(Sequence("root", Call(), second), Response);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Empty(Node(result.Value!.State, "call").Outputs);
        Assert.Empty(Node(result.Value!.State, "second").Outputs);
    }

    [Fact]
    public async Task A_use_of_a_variable_two_requests_capture_into_is_refused_once()
    {
        var second = Activity("second", "Elsa.SendHttpRequest", ("url", Literal(Url, "Uri")), ("result", Captured(Response.Id)));

        var result = await ConvertAsync(Sequence("root", Call(), second, Write("getAcmeResponse()")), Response);

        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
        Assert.Equal("node", error.Metadata["ActivityNodeId"]);
    }

    // A loop's current value captured into the same variable would otherwise bind the read to the loop's item.
    [Theory]
    [InlineData("JavaScript", "getAcmeResponse().StatusCode")]
    [InlineData("JavaScript", "getVariable('AcmeResponse')")]
    [InlineData("Liquid", "{{ Variables.AcmeResponse }}")]
    public async Task A_use_in_a_loop_whose_current_value_shares_the_variable_is_refused(string language, string read)
    {
        var loop = Activity("loop", "Elsa.ForEach", ("items", Literal("[1]", "Object")), ("currentValue", Captured(Response.Id)));
        loop.AdditionalProperties["body"] = Port(Sequence("body", Call(), Activity("node", "Elsa.WriteLine", ("text", Expression(language, read)))));

        var result = await ConvertAsync(Sequence("root", loop), Response);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d =>
            // The loop writes the variable too, so the finding says which write the use sees is not decided.
            d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable && d.Metadata["ActivityNodeId"] == "node" &&
            d.Message.Contains("Send HTTP Request 'call' captures its Result into it, and 1 other activity also writes it", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_capture_into_an_id_declared_twice_stays_refused_at_the_capture()
    {
        var twin = new Elsa3Variable { Id = Response.Id, Name = "AcmeTwin", TypeName = "Object" };

        var result = await ConvertAsync(Sequence("root", Call()), Response, twin);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d =>
            d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable && d.Metadata["ActivityNodeId"] == "call");
    }

    [Theory]
    [InlineData("HttpResponseMessage")]
    [InlineData("System.Net.Http.HttpResponseMessage, System.Net.Http")]
    public async Task A_variable_declared_as_the_response_type_raises_no_unregistered_type_notice(string typeName)
    {
        var typed = new Elsa3Variable { Id = Response.Id, Name = Response.Name, TypeName = typeName };
        var other = new Elsa3Variable { Id = "acme-other", Name = "AcmeOther", TypeName = "Acme.Unregistered, Acme" };

        var result = await ConvertAsync(Sequence("root", Call()), typed, other);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var notice = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ImportDiagnosticCodes.VariableTypeUnregistered);
        Assert.Equal("AcmeOther", notice.Metadata["VariableName"]);
    }

    [Fact]
    public async Task Another_variable_of_the_same_name_keeps_its_unregistered_type_notice()
    {
        var typed = new Elsa3Variable { Id = Response.Id, Name = Response.Name, TypeName = "HttpResponseMessage" };
        var twin = new Elsa3Variable { Id = "acme-twin", Name = Response.Name, TypeName = "Acme.Unregistered, Acme" };

        var result = await ConvertAsync(Sequence("root", Call()), typed, twin);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var notice = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ImportDiagnosticCodes.VariableTypeUnregistered);
        Assert.Equal("$.variables[1]", notice.Path);
    }

    // Elsa 3 kept a loop's per-pass value in a block with this id, which a by-name read of CurrentValue reaches.
    [Fact]
    public async Task A_capture_into_an_undeclared_slot_with_a_loops_per_pass_id_stays_refused_at_the_capture()
    {
        var call = Activity("call", "Elsa.FlowSendHttpRequest", ("url", Literal(Url, "Uri")), ("result", Captured("currentValueVariable")));
        var loop = Activity("loop", "Elsa.ForEach", ("items", Literal("[1]", "Object")));
        loop.AdditionalProperties["body"] = Port(Sequence("body", call, Write("getVariable('CurrentValue')")));

        var result = await ConvertAsync(Sequence("root", loop));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d =>
            d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable && d.Metadata["ActivityNodeId"] == "call");
    }

    // The variable is also written by a Set Variable. Which write a reader sees depends on the order the workflow
    // runs in, which the conversion does not follow, so the finding says it cannot decide and gives the one change in
    // Elsa 3 that settles it: a variable of its own for the Result capture.
    [Fact]
    public async Task A_use_of_a_variable_other_activities_also_write_says_it_cannot_be_decided()
    {
        var set = Activity("set", "Elsa.SetVariable", ("value", Literal("acme")));
        set.AdditionalProperties["variable"] = JsonSerializer.SerializeToElement(new { id = Response.Id, name = Response.Name, typeName = "Object" });

        var result = await ConvertAsync(Sequence("root", Call(), set, Write("getAcmeResponse()")), Response);

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
        Assert.StartsWith("This uses variable 'AcmeResponse'. Send HTTP Request 'call' captures its Result into it, and 1 other activity also writes it. " +
                          "The conversion cannot decide which of those writes this use sees", error.Message, StringComparison.Ordinal);
        Assert.StartsWith("In Elsa 3, give the Result capture of 'call' a variable of its own and run the migration again", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("Before: ", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("After: ", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("Check every use that runs after 'call' and before the next write of the variable", error.Guidance, StringComparison.Ordinal);
    }

    private static Elsa3Activity Call(string type = "Elsa.FlowSendHttpRequest") =>
        Activity("call", type, ("url", Literal(Url, "Uri")), ("result", Captured(Response.Id)));

    private static Elsa3Activity Write(string script) =>
        Activity("node", "Elsa.WriteLine", ("text", Expression("JavaScript", script)));

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(
        Elsa3Activity root, params Elsa3Variable[] variables) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root, variables: variables));
}
