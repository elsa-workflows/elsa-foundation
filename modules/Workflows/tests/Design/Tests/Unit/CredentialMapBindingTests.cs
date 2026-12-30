using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Credentials;
using Elsa.Workflows.Design.Core.Models;
using Xunit;

namespace Elsa.Workflows.Design.Tests.Unit;

public sealed class CredentialMapBindingTests
{
    private static readonly string[] Keys = ["Authorization", "X-Api-Key"];

    [Theory]
    [InlineData("Literal", """{"Authorization":"value"}""")]
    [InlineData("Object", """{"X-Note":["value"],"authorization":["value"]}""")]
    [InlineData("Object", """{" Authorization ":"value"}""")]
    [InlineData("Object", """{"Authorization":""}""")]
    [InlineData("Object", """{"Authorization":"value",""")] // not valid JSON, but stored with the draft all the same
    [InlineData("JavaScript", "({ Authorization: 'Bearer value' })")]
    [InlineData("JavaScript", "({ 'X-Note': 'value',\n  \"authorization\" : 'Bearer ' + variables.token })")]
    [InlineData("JavaScript", "const headers = {}; headers.Authorization = 'value'; return headers;")]
    [InlineData("JavaScript", """JSON.parse("{\"Authorization\":\"value\"}")""")]
    [InlineData("CSharp", """new Dictionary<string, string> { ["Authorization"] = "value" }""")]
    [InlineData("Liquid", """{"Authorization":"Bearer {{ Variables.token }}"}""")]
    public void A_credential_key_that_the_definition_writes_out_is_found(string expressionType, string text) =>
        Assert.Equal(["Authorization"], Find(expressionType, text));

    [Theory]
    [InlineData("Object", """{"X-Note":"the \"Authorization\" header"}""")]
    [InlineData("Object", """{"X-Authorization":"value","Authorization-Note":"value"}""")]
    [InlineData("JavaScript", "({ 'X-Auth': authorization })")]
    [InlineData("JavaScript", "({ 'X-Auth': variables.authorization })")]
    [InlineData("JavaScript", "({ 'X-Auth': known ? authorization : '' })")]
    [InlineData("JavaScript", "({ ['Author' + 'ization']: 'value' })")]
    [InlineData("Variable", "authorization")]
    public void Any_other_text_is_accepted(string expressionType, string text) => Assert.Empty(Find(expressionType, text));

    [Fact]
    public void A_map_stored_as_an_object_names_every_credential_key_it_sets() =>
        Assert.Equal(Keys, Find("Object", new Dictionary<string, string[]> { ["x-api-key"] = ["value"], ["Authorization"] = ["value"] }));

    [Fact]
    public void The_source_of_a_portable_expression_is_read() =>
        Assert.Equal(["Authorization"], Find("JavaScript", new { language = "JavaScript", capabilityProfile = "", source = "({ Authorization: 'value' })" }));

    [Fact]
    public void An_unbound_input_and_an_input_without_credential_keys_are_accepted()
    {
        Assert.Empty(CredentialMapBinding.FindCredentialKeys(Keys, ArgumentState.Null("headers")));
        Assert.Empty(CredentialMapBinding.FindCredentialKeys(null, Bind("Object", """{"Authorization":"value"}""")));
    }

    private static IReadOnlyList<string> Find(string expressionType, object value) =>
        CredentialMapBinding.FindCredentialKeys(Keys, Bind(expressionType, value));

    private static ArgumentState Bind(string expressionType, object value) =>
        new("headers", new ArgumentValue(JsonSerializer.SerializeToElement(value), expressionType), null, null, null, null);
}
