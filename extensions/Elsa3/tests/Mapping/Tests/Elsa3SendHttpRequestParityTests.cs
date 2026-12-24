using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;
using static Elsa3.Mapping.Tests.Elsa3FlowchartDiagnosticsTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 1250: Elsa 3 Send HTTP Request converts faithfully wherever that is safe: header maps from any source with a
/// string or an array per header, a computed Authorization folded into the request headers, computed request bodies,
/// and ParsedContent captured as the response body; what cannot convert is refused with guidance for its case.
/// </summary>
public sealed class Elsa3SendHttpRequestParityTests
{
    private const string Url = "https://api.acme.example/orders";

    // ── Part 1: request headers and authorization ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_literal_header_map_keeps_several_values_per_header()
    {
        var result = await ConvertAsync(("requestHeaders", Literal("""{"Accept":["application/json","text/plain"],"X-Acme-Tenant":"north"}""", "HttpHeaders")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var headers = Input(Call(result), "RequestHeaders");
        Assert.Equal("""{"Accept":["application/json","text/plain"],"X-Acme-Tenant":"north"}""", Text(headers));
    }

    [Theory]
    [InlineData("HttpHeaders")]
    [InlineData("Object")]
    public async Task A_script_header_map_converts_without_a_type_mismatch(string declared)
    {
        var result = await ConvertAsync(("requestHeaders", Expression("JavaScript", "return { 'X-Acme-Tenant': 'north' };", declared)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var source = Source(Input(Call(result), "RequestHeaders"));
        Assert.Contains("X-Acme-Tenant", source);
        // Elsa 3 read a JSON map from a string result.
        Assert.Contains("JSON.parse($elsa3HeaderMap)", source);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "VF-IMP-008");
    }

    [Fact]
    public async Task A_literal_header_map_with_a_header_named_twice_is_refused_not_thrown()
    {
        var result = await ConvertAsync(("requestHeaders", Literal("""{"X-A":"1","X-A":"2"}""", "HttpHeaders")));

        Assert.False(result.Succeeded);
        Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
    }

    [Fact]
    public async Task A_Liquid_header_map_is_refused()
    {
        var result = await ConvertAsync(("requestHeaders", Expression("Liquid", "{\"X-Acme\":\"{{ Variables.A }}\"}", "HttpHeaders")));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.Contains("JavaScript", error.Guidance);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Empty_literal_content_without_a_content_type_is_refused_at_the_content_type(bool literalNullContentType)
    {
        // Elsa 3 sent no body without a content type; Elsa 4 would send the empty body, so the conversion refuses.
        var result = literalNullContentType
            ? await ConvertAsync(("content", Literal("")), ("contentType", JsonDocument.Parse("""{"typeName":"String","expression":{"type":"Literal","value":null}}""").RootElement.Clone()))
            : await ConvertAsync(("content", Literal("")));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d => d.IsError && d.Path!.EndsWith(".contentType", StringComparison.Ordinal));
    }

    [Fact]
    public void A_blank_header_script_result_is_no_headers()
    {
        // Elsa 3 converted a blank string to null: no headers. JSON.parse('') would fault.
        Assert.Contains("$elsa3HeaderMap.trim() === '' ? {} : JSON.parse($elsa3HeaderMap)", Elsa3ActivityNormalizer.HeaderMapScript("return '';"));
    }

    [Fact]
    public async Task A_script_authorization_is_folded_into_the_request_headers_with_a_warning()
    {
        var result = await ConvertAsync(
            ("requestHeaders", Literal("""{"X-Acme-Tenant":"north"}""", "HttpHeaders")),
            ("authorization", Expression("JavaScript", "return 'Bearer ' + 'acme-token';")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var source = Source(Input(Call(result), "RequestHeaders"));
        Assert.Contains("'Bearer ' + 'acme-token'", source);
        Assert.Contains("\"X-Acme-Tenant\":\"north\"", source);
        Assert.Contains("$elsa3RequestHeaders['Authorization'] = String($elsa3Authorization)", source);
        Assert.Contains(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.HttpAuthorizationUseConnection);
        // Elsa 3 validated the header (validation left on).
        Assert.Contains(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.AuthHeaderUnvalidated);
    }

    [Fact]
    public async Task A_folded_authorization_whose_validation_was_off_raises_no_validation_warning()
    {
        var result = await ConvertAsync(
            ("authorization", Expression("JavaScript", "'Bearer ' + 'acme-token'")),
            ("disableAuthorizationHeaderValidation", Literal("true", "Boolean")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains("return 'Bearer ' + 'acme-token'", Source(Input(Call(result), "RequestHeaders")));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.AuthHeaderUnvalidated);
    }

    [Fact]
    public async Task A_script_header_map_and_a_script_authorization_fold_into_one_script()
    {
        var result = await ConvertAsync(
            ("requestHeaders", Expression("JavaScript", "return { 'X-Acme-Tenant': 'north' };", "HttpHeaders")),
            ("authorization", Expression("JavaScript", "return 'Bearer acme-token';")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var source = Source(Input(Call(result), "RequestHeaders"));
        Assert.Contains("'X-Acme-Tenant': 'north'", source);
        Assert.Contains("'Bearer acme-token'", source);
    }

    [Theory]
    [InlineData("String")]
    [InlineData("Object")]
    public async Task An_authorization_read_from_a_text_variable_is_folded(string variableType)
    {
        var variables = new[] { new Elsa3Variable { Id = "token-id", Name = "AcmeToken", TypeName = variableType } };
        var result = await ConvertAsync(variables, ("authorization", Expression("Variable", "token-id")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.HttpAuthorizationUseConnection);
        Assert.Contains("AcmeToken", Source(Input(Call(result), "RequestHeaders")));
    }

    [Fact]
    public async Task An_authorization_read_from_a_variable_that_cannot_hold_text_is_refused()
    {
        var variables = new[] { new Elsa3Variable { Id = "count-id", Name = "AcmeCount", TypeName = "Int32" } };
        var result = await ConvertAsync(variables, ("authorization", Expression("Variable", "count-id", "Int32")));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.Contains("cannot hold the header's text", error.Message);
        Assert.Contains("http connection", error.Guidance);
    }

    [Fact]
    public async Task An_authorization_read_from_a_generic_collection_of_strings_is_refused()
    {
        var variables = new[] { new Elsa3Variable { Id = "list-id", Name = "AcmeList", TypeName = "System.Collections.Generic.List`1[[System.String, System.Private.CoreLib]], System.Private.CoreLib" } };
        var result = await ConvertAsync(variables, ("authorization", Expression("Variable", "list-id")));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract && d.Message.Contains("cannot hold the header's text", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("JavaScript")]
    [InlineData("Liquid")]
    public async Task A_blank_authorization_script_folds_nothing_and_warns_nothing(string syntax)
    {
        var result = await ConvertAsync(("authorization", Expression(syntax, "  ")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is Elsa3ActivityDiagnosticCodes.HttpAuthorizationUseConnection or Elsa3ActivityDiagnosticCodes.AuthHeaderUnvalidated);
        Assert.DoesNotContain(Call(result).Inputs, input => input.ReferenceKey == "RequestHeaders");
    }

    [Fact]
    public async Task A_literal_authorization_is_refused_with_connection_guidance()
    {
        var result = await ConvertAsync(("authorization", Literal("Bearer acme-literal")));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.HttpAuthorizationLiteral);
        Assert.DoesNotContain("acme-literal", error.Message);
        Assert.Contains("select it in the Connection input of the converted activity", error.Guidance);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.HttpAuthorizationUseConnection);
    }

    [Theory]
    [InlineData("Liquid", "Bearer {{ Variables.AcmeToken }}")]
    [InlineData("Object", "\"Bearer acme\"")]
    public async Task An_authorization_the_fold_cannot_compose_is_refused(string syntax, string value)
    {
        var result = await ConvertAsync(("authorization", Expression(syntax, value)));

        Assert.False(result.Succeeded);
        Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract && d.Path!.EndsWith(".authorization", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_variable_header_map_beside_a_script_authorization_is_refused()
    {
        var variables = new[] { new Elsa3Variable { Id = "headers-id", Name = "AcmeHeaders", TypeName = "Object" } };
        var headers = JsonSerializer.SerializeToElement(new { typeName = "HttpHeaders", expression = new { type = "Variable", value = new { id = "headers-id", name = "AcmeHeaders" } } });
        var result = await ConvertAsync(variables, ("requestHeaders", headers), ("authorization", Expression("JavaScript", "return 'Bearer acme';")));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.Contains("RequestHeaders", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task No_authorization_raises_no_authorization_warning(string? value)
    {
        var result = value is null ? await ConvertAsync() : await ConvertAsync(("authorization", Literal(value)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is Elsa3ActivityDiagnosticCodes.HttpAuthorizationUseConnection or Elsa3ActivityDiagnosticCodes.AuthHeaderUnvalidated);
        Assert.DoesNotContain(Call(result).Inputs, input => input.ReferenceKey == "RequestHeaders");
    }

    // ── Part 2: request body ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Literal_empty_content_converts()
    {
        var result = await ConvertAsync(("content", Literal("")), ("contentType", Literal("text/plain")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("", Text(Input(Call(result), "Content")));
    }

    [Theory]
    [InlineData("Liquid", "{{ Variables.AcmeNote }}")]
    [InlineData("Variable", "note-id")]
    public async Task Text_content_is_carried_whatever_the_content_type(string syntax, string value)
    {
        // Elsa 3 stored every Content as Object; a Liquid template is text, and so is a String variable.
        var variables = new[] { new Elsa3Variable { Id = "note-id", Name = "AcmeNote", TypeName = "String" } };
        var content = syntax == "Variable"
            ? JsonSerializer.SerializeToElement(new { typeName = "Object", expression = new { type = "Variable", value = new { id = value, name = "AcmeNote" } } })
            : Expression(syntax, value, "Object");
        var result = await ConvertAsync(variables, ("content", content), ("contentType", Literal("text/plain")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains("AcmeNote", JsonSerializer.Serialize(Input(Call(result), "Content").Value.Value));
    }

    [Theory]
    [InlineData("application/x-www-form-urlencoded", false)]
    [InlineData("text/plain", true)]
    public async Task Liquid_content_with_a_form_or_computed_content_type_is_refused(string contentType, bool computedType)
    {
        var type = computedType ? Expression("JavaScript", "return getAcmeFormat();") : Literal(contentType);
        var result = await ConvertAsync(("content", Expression("Liquid", "sku={{ 1 }}", "Object")), ("contentType", type));

        Assert.False(result.Succeeded);
        Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
    }

    // A script that only returns one string is that string: the content type converts as the literal.
    [Theory]
    [InlineData("return 'text/xml'")]
    [InlineData("return \"text/xml\";")]
    [InlineData("  'text/xml' ; ")]
    public async Task A_content_type_script_that_returns_one_string_converts_as_that_literal(string script)
    {
        var result = await ConvertAsync(("content", Expression("Liquid", "<acme>{{ 1 }}</acme>", "Object")), ("contentType", Expression("JavaScript", script)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("text/xml", Text(Input(Call(result), "ContentType")));
    }

    // Anything that is not provably one string stays computed, and the finding says what to change in Elsa 3.
    [Theory]
    [InlineData("return 'text/' + 'xml';")]
    [InlineData("return `text/xml`;")]
    [InlineData("return 'text/xml'; return 'application/json';")]
    [InlineData("return 'text\\u002fxml';")]
    [InlineData("return\n'text/xml';")]
    public async Task A_content_type_script_that_is_not_one_plain_string_stays_refused(string script)
    {
        var result = await ConvertAsync(("content", Expression("Liquid", "<acme>{{ 1 }}</acme>", "Object")), ("contentType", Expression("JavaScript", script)));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract && d.Path!.EndsWith(".content", StringComparison.Ordinal));
        Assert.StartsWith("In Elsa 3, give ContentType a literal media type", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("A script that only returns one string ('return \"text/xml\";') already converts as that literal.", error.Guidance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_ParsedContent_capture_with_a_duplicated_property_does_not_crash()
    {
        var variables = new[] { new Elsa3Variable { Id = "AcmeOrderResponse", Name = "AcmeOrderResponse", TypeName = "Object" } };
        var capture = JsonDocument.Parse("""{"typeName":"Object","memoryReference":{"id":"x"},"memoryReference":{"id":"AcmeOrderResponse"}}""").RootElement.Clone();
        var result = await ConvertAsync(variables, ("parsedContent", capture));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(AuthoredValueConversionMode.Json, Assert.Single(Call(result).Outputs, output => output.ReferenceKey == "ResponseBody").Conversion?.Mode);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("application/problem+json")]
    [InlineData("application/vnd.acme")]
    // Elsa 3 matched writers by exact media type, so a differently cased text type fell back to the JSON writer.
    [InlineData("Text/Plain")]
    // Elsa 3.6.3 never registers its binary writer, so octet-stream went through the JSON fallback too.
    [InlineData("application/octet-stream")]
    public async Task Object_script_content_with_a_JSON_writer_type_is_sent_as_JSON_text(string contentType)
    {
        var result = await ConvertAsync(("content", Expression("JavaScript", "return { sku: 'ACME-1', qty: 2 };", "Object")), ("contentType", Literal(contentType)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var source = Source(Input(Call(result), "Content"));
        Assert.Contains("return { sku: 'ACME-1', qty: 2 };", source);
        Assert.Contains("typeof $elsa3Content === 'string' ? $elsa3Content : JSON.stringify($elsa3Content)", source);
    }

    [Theory]
    [InlineData("{ \"sku\": \"ACME-1\", \"qty\": 2 }", "application/json")]
    [InlineData("\"abc\"", "application/json")]
    [InlineData("<acme/>", "application/xml")]
    public async Task Object_expression_content_is_sent_as_authored(string authored, string contentType)
    {
        // Elsa 3 evaluated an Object value for an object input to its authored text, and its writers sent text as is.
        var result = await ConvertAsync(("content", Expression("Object", authored, "Object")), ("contentType", Literal(contentType)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(authored, Text(Input(Call(result), "Content")));
    }

    [Theory]
    [InlineData("application/x-www-form-urlencoded", "encodeURIComponent")]
    public async Task Script_content_for_the_form_writer_is_refused_with_its_guidance(string contentType, string guidance)
    {
        var result = await ConvertAsync(("content", Expression("JavaScript", "return { sku: 'ACME-1' };", "Object")), ("contentType", Literal(contentType)));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.Contains(guidance, error.Message + " " + error.Guidance);
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/xml")]
    public async Task Script_content_for_the_text_or_XML_writer_sends_text_and_checks_the_rest_at_run_time(string contentType)
    {
        var result = await ConvertAsync(("content", Expression("JavaScript", "return 'Hello ' + 'Acme';", "Object")), ("contentType", Literal(contentType)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var source = Source(Input(Call(result), "Content"));
        Assert.Contains("return 'Hello ' + 'Acme';", source);
        Assert.Contains("typeof $elsa3Content === 'string') return $elsa3Content;", source);
        Assert.Contains("throw new Error(", source);
        Assert.Contains("with content type ", source);
        Assert.Contains(contentType, source);
        Assert.Contains(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.HttpContentTextOnly);
    }

    [Fact]
    public async Task Object_content_with_a_computed_content_type_is_refused()
    {
        var result = await ConvertAsync(("content", Expression("JavaScript", "return { sku: 'ACME-1' };", "Object")), ("contentType", Expression("JavaScript", "return getAcmeFormat();")));

        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.Contains("computed", error.Message);
    }

    [Fact]
    public async Task Object_content_read_from_a_variable_is_refused()
    {
        var variables = new[] { new Elsa3Variable { Id = "order-id", Name = "AcmeOrder", TypeName = "Object" } };
        var result = await ConvertAsync(variables, ("content", Expression("Variable", "order-id", "Object")), ("contentType", Literal("application/json")));

        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.Contains("JavaScript expression", error.Guidance);
    }

    // ── Part 3: response reading and warnings ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ParsedContent_captured_into_an_Object_variable_captures_ResponseBody_as_JSON()
    {
        var variables = new[] { new Elsa3Variable { Id = "AcmeOrderResponse", Name = "AcmeOrderResponse", TypeName = "Object" } };
        var result = await ConvertAsync(variables, ("parsedContent", Captured("AcmeOrderResponse")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var capture = Assert.Single(Call(result).Outputs, output => output.ReferenceKey == "ResponseBody");
        Assert.Equal(AuthoredValueConversionMode.Json, capture.Conversion?.Mode);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.HttpParsedContentJson);
        Assert.Contains("is not valid JSON faults the capture", warning.Message);
        Assert.Contains("served as text/plain or without a content type is now parsed", warning.Message);
    }

    [Fact]
    public async Task ParsedContent_captured_into_a_String_variable_captures_ResponseBody_as_text()
    {
        var variables = new[] { new Elsa3Variable { Id = "AcmeText", Name = "AcmeText", TypeName = "String" } };
        // The export writes the output's own type, Object; the variable's type decides.
        var result = await ConvertAsync(variables, ("parsedContent", Captured("AcmeText")));

        // Decided 2026-12-07: the body as text, with no conversion, and a warning that names where Elsa 3 differed.
        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var capture = Assert.Single(Call(result).Outputs, output => output.ReferenceKey == "ResponseBody");
        Assert.Null(capture.Conversion);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.HttpParsedContentText);
        Assert.False(warning.IsError);
        Assert.StartsWith("Output 'parsedContent' is captured into String variable 'AcmeText' as the response body as text", warning.Message, StringComparison.Ordinal);
        Assert.Contains("(a) An empty body: Elsa 3 stored null, Elsa 4 stores an empty text ('').", warning.Message, StringComparison.Ordinal);
        Assert.Contains("(b) Any other content type (text/csv, a download), or an answer without a Content-Type header: Elsa 3 stored a file object", warning.Message, StringComparison.Ordinal);
        Assert.Contains("(c) A Content-Type that names a charset other than UTF-8: Elsa 3 read the bytes as UTF-8 all the same", warning.Message, StringComparison.Ordinal);
        // No change is asked for an endpoint that answers JSON, XML or text with a body; the null check has an example.
        Assert.StartsWith("No action is needed when the endpoint always answers with a body, in UTF-8, with a JSON, XML, text/plain or text/html content type.", warning.Guidance, StringComparison.Ordinal);
        Assert.Contains("Before: 'if (getAcmeBody() == null) { return \"no answer\"; }'. After: 'if (!getAcmeBody()) { return \"no answer\"; }'", warning.Guidance, StringComparison.Ordinal);
        Assert.Contains("An option, not a need: when the endpoint always answers with JSON and the readers want the parsed value, change the type of variable 'AcmeText' from String to Object in Elsa 3", warning.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain("after conversion", warning.Guidance, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is Elsa3ActivityDiagnosticCodes.HttpParsedContentJson or Elsa3ActivityDiagnosticCodes.MemberSemanticsChanged);
    }

    [Fact]
    public async Task A_null_literal_authorization_with_a_serialized_memory_reference_folds_nothing()
    {
        var authorization = JsonDocument.Parse("""{"typeName":"String","expression":{"type":"Literal"},"memoryReference":{"id":"x:input-1"}}""").RootElement.Clone();
        var result = await ConvertAsync(("authorization", authorization));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(Call(result).Inputs, input => input.ReferenceKey == "RequestHeaders");
    }

    [Fact]
    public async Task A_literal_header_map_naming_Authorization_beside_a_script_authorization_is_refused()
    {
        var result = await ConvertAsync(
            ("requestHeaders", Literal("""{"authorization":"Basic acme"}""", "HttpHeaders")),
            ("authorization", Expression("JavaScript", "return 'Bearer acme';")));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.Contains("names an Authorization header of its own", error.Message);
    }

    [Fact]
    public async Task ParsedContent_captured_into_a_slot_that_is_no_workflow_variable_is_refused()
    {
        var result = await ConvertAsync(("parsedContent", Captured("acme-slot")));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.MemberSemanticsChanged);
        Assert.Contains("not a workflow variable", error.Message);
    }

    [Fact]
    public async Task ParsedContent_captured_into_a_typed_variable_stays_refused_with_Elsa_3_guidance()
    {
        var variables = new[] { new Elsa3Variable { Id = "AcmeCount", Name = "AcmeCount", TypeName = "Int32" } };
        var result = await ConvertAsync(variables, ("parsedContent", Captured("AcmeCount", "Int32")));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.MemberSemanticsChanged);
        Assert.StartsWith("In Elsa 3, change the type of variable 'AcmeCount' from Int32 to Object and run the migration again", error.Guidance);
    }

    /// <summary>
    /// #6341: Elsa 3's Send HTTP Request completed with Done whatever happened to the request (2xx, another status, a
    /// connection failure or a time-out), so its Done connection converts to one from each of those Elsa 4 outcomes.
    /// </summary>
    [Theory]
    [InlineData("Done")]
    // A connection without a source port leaves from Done.
    [InlineData(null)]
    [InlineData("")]
    public async Task A_non_flow_request_goes_on_from_Done_after_every_result(string? port)
    {
        var chart = Flowchart("root", Activity("call", "Elsa.SendHttpRequest", ("url", Literal(Url, "Uri"))), Write("after"));
        var connection = Connect("call", "Done", "after");
        connection.Source.Port = port!;
        chart.Connections = [connection];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["call:Done->after", "call:Failed->after", "call:Timeout->after"], Elsa3FlowchartFixtures.Connections(result.Value!.State.RootActivity!));
    }

    /// <summary>#6341: Elsa 4's own time-out is 60 seconds, so a request keeps the time-out the Elsa 3 host used.</summary>
    [Theory]
    [InlineData("Elsa.SendHttpRequest")]
    [InlineData("Elsa.FlowSendHttpRequest")]
    public async Task A_request_keeps_the_time_out_of_the_Elsa_3_host(string type)
    {
        // Elsa 3 exports the non-flow activity's unused Timeout port as null.
        (string, JsonElement)[] port = type == "Elsa.SendHttpRequest" ? [("timeout", JsonSerializer.SerializeToElement<object?>(null))] : [];

        var result = await ConvertRequestAsync(type, new Elsa3MappingFeature { SourceHttpTimeout = TimeSpan.FromSeconds(100) }, port);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("00:01:40", Text(Input(Call(result), "Timeout")));
    }

    [Theory]
    [InlineData("Elsa.SendHttpRequest")]
    [InlineData("Elsa.FlowSendHttpRequest")]
    public async Task A_request_is_refused_while_the_time_out_of_the_Elsa_3_host_is_unknown(string type)
    {
        var result = await ConvertRequestAsync(type, new Elsa3MappingFeature());

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.HttpTimeoutUnknown);
        Assert.True(error.IsError);
        Assert.Equal("$.root.activities[0]", error.Path);
        Assert.Contains("SourceHttpTimeout", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("--source-http-timeout", error.Guidance, StringComparison.Ordinal);
    }

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertRequestAsync(
        string type, Elsa3MappingFeature feature, params (string Name, JsonElement Value)[] properties) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(),
            ConversionServices.Definition(Flowchart("root", Activity("call", type, [("url", Literal(Url, "Uri")), .. properties]))), feature: feature);

    [Fact]
    public async Task A_non_flow_request_keeps_each_Done_connection_and_a_join_after_it()
    {
        var chart = Flowchart("root",
            Activity("call", "Elsa.SendHttpRequest", ("url", Literal(Url, "Uri"))), Write("left"), Write("right"),
            Activity("join", "Elsa.FlowJoin", ("mode", Literal("WaitAll"))), Write("after"));
        chart.Connections =
        [
            Connect("call", "Done", "left"), Connect("call", "Done", "right"),
            Connect("left", "Done", "join"), Connect("right", "Done", "join"), Connect("join", "Done", "after")
        ];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var connections = Elsa3FlowchartFixtures.Connections(result.Value!.State.RootActivity!);
        foreach (var outcome in new[] { "Done", "Failed", "Timeout" })
        {
            Assert.Contains($"call:{outcome}->left", connections);
            Assert.Contains($"call:{outcome}->right", connections);
        }
    }

    [Fact]
    public async Task A_flow_request_keeps_its_own_routes()
    {
        var chart = Flowchart("root", Activity("call", "Elsa.FlowSendHttpRequest", ("url", Literal(Url, "Uri"))), Write("after"), Write("late"));
        chart.Connections = [Connect("call", "Done", "after"), Connect("call", "Timeout", "late")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["call:200->after", "call:Unmatched status code->after", "call:Timeout->late"], Elsa3FlowchartFixtures.Connections(result.Value!.State.RootActivity!));
    }

    private static ActivityNode Call(Elsa3MigrationResult<Elsa3ConvertedDefinition> result) => Node(result.Value!.State, "call");

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(params (string Name, JsonElement Value)[] properties) =>
        ConvertAsync([], properties);

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(
        IEnumerable<Elsa3Variable> variables, params (string Name, JsonElement Value)[] properties)
    {
        var all = new List<(string, JsonElement)> { ("url", Literal(Url, "Uri")), ("method", Literal("POST")) };
        all.AddRange(properties);
        var chart = Flowchart("root", Activity("call", "Elsa.FlowSendHttpRequest", all.ToArray()));
        return ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart, variables: variables));
    }
}
