using System.Text.Json;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.Liquid;
using Elsa.Expressions.Liquid.Services;
using Elsa.Primitives.Models;
using Fluid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Expressions.Tests;

public sealed class LiquidExplicitParametersTests
{
    [Fact]
    public async Task Exposes_only_declared_json_parameter_roots()
    {
        var request = Request(
            "{{ customer.name }}:{{ customer.address.city }}",
            new Dictionary<string, JsonElement>
            {
                ["customer"] = JsonSerializer.SerializeToElement(new
                {
                    name = "Ada",
                    address = new { city = "London" }
                })
            });

        var result = await Handler().EvaluateAsync(request);

        Assert.Equal(JsonValueKind.String, result.ValueKind);
        Assert.Equal("Ada:London", result.GetString());
    }

    [Fact]
    public async Task Rejects_ambient_workflow_context_or_services_as_undeclared_parameters()
    {
        var request = Request(
            "[{{ Variables }}][{{ Input }}][{{ ExpressionExecutionContext }}][{{ Services }}][{{ Configuration }}]",
            new Dictionary<string, JsonElement>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Handler().EvaluateAsync(request));

        Assert.Contains("undeclared parameter", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Portable_handler_has_no_configuration_access()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Secret"] = "must-not-leak" })
            .Build());
        new LiquidExpressionsFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var handler = scope.ServiceProvider.GetServices<IPortableExpressionHandler>().Single();
        var request = Request("{{ Configuration.Secret }}", new Dictionary<string, JsonElement>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await handler.EvaluateAsync(request));

        Assert.Contains("undeclared parameter", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("must-not-leak", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Configuration")]
    [InlineData("Environment")]
    [InlineData("Services")]
    [InlineData("DateTime")]
    [InlineData("Guid")]
    [InlineData("Random")]
    [InlineData("now")]
    [InlineData("today")]
    public async Task Rejects_each_ambient_host_or_nondeterministic_root(string root)
    {
        var request = Request($"{{{{ {root} }}}}", new Dictionary<string, JsonElement>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Handler().EvaluateAsync(request));

        Assert.Contains("undeclared parameter", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Does_not_register_the_time_dependent_date_filter()
    {
        var request = Request("{{ 'now' | date: '%s' }}", new Dictionary<string, JsonElement>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Handler().EvaluateAsync(request));

        Assert.Contains("binding-readonly-v1", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{{ text | base64 }}", "aMOpbGxv")]
    [InlineData("{{ number | base64 }}", "MS41")]
    [InlineData("{{ flag | base64 }}", "dHJ1ZQ==")]
    [InlineData("{{ list | base64 }}", "WzEsImEiXQ==")]
    [InlineData("{{ customer | base64 }}", "eyJuYW1lIjoiQWRhIiwiYWdlIjozNn0=")]
    [InlineData("{{ nothing | base64 }}", "")]
    [InlineData("{{ customer | keys | join: ',' }}", "name,age")]
    [InlineData("{% assign fields = customer | keys %}{% for field in fields %}[{{ field }}]{% endfor %}", "[name][age]")]
    public async Task Offers_the_base64_and_keys_filters_of_Elsa_3(string source, string expected)
    {
        var request = Request(source, new Dictionary<string, JsonElement>
        {
            ["text"] = JsonSerializer.SerializeToElement("héllo"),
            ["number"] = JsonSerializer.SerializeToElement(1.5m),
            ["flag"] = JsonSerializer.SerializeToElement(true),
            ["list"] = JsonSerializer.SerializeToElement(new object[] { 1, "a" }),
            ["customer"] = JsonSerializer.SerializeToElement(new { name = "Ada", age = 36 }),
            ["nothing"] = JsonSerializer.SerializeToElement<object?>(null)
        });

        Assert.Equal(expected, (await Handler().EvaluateAsync(request)).GetString());
    }

    [Fact]
    public async Task Refuses_the_keys_of_a_value_that_is_not_an_object()
    {
        var request = Request("{{ text | keys }}", new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement("a") });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Handler().EvaluateAsync(request));

        Assert.Equal("The Liquid filter 'keys' needs an object.", exception.Message);
    }

    [Theory]
    [InlineData("{{ text | uppercase }}")]
    [InlineData("{% if false %}{{ text | upcase | uppercase }}{% endif %}")]
    [InlineData("{% for i in (1..2) %}{% capture copy %}{{ text | uppercase }}{% endcapture %}{% endfor %}")]
    [InlineData("{% assign copy = text | uppercase %}")]
    public async Task Refuses_a_filter_that_does_not_exist(string source)
    {
        var request = Request(source, new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement("a") });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Handler().EvaluateAsync(request));

        Assert.Equal("There is no Liquid filter 'uppercase'.", exception.Message);
    }

    [Fact]
    public async Task Local_assignment_cannot_write_back_to_the_parameter_snapshot()
    {
        var request = Request(
            "{% assign order = 'changed' %}{{ order }}",
            new Dictionary<string, JsonElement>
            {
                ["order"] = JsonSerializer.SerializeToElement(new { status = "original" })
            });

        var result = await Handler().EvaluateAsync(request);

        Assert.Equal("changed", result.GetString());
        Assert.Equal("original", request.ParameterValues["order"].GetProperty("status").GetString());
    }

    [Fact]
    public async Task Returns_the_rendered_value_as_json()
    {
        var request = Request(
            "{{ orderNumber }}",
            new Dictionary<string, JsonElement>
            {
                ["orderNumber"] = JsonSerializer.SerializeToElement(42)
            });

        var result = await Handler().EvaluateAsync(request);

        Assert.Equal(JsonValueKind.String, result.ValueKind);
        Assert.Equal("42", result.GetString());
    }

    [Theory]
    [InlineData("Int32", JsonValueKind.Number)]
    [InlineData("Decimal", JsonValueKind.Number)]
    [InlineData("Boolean", JsonValueKind.True)]
    public async Task Normalizes_primitive_results_to_the_declared_json_kind(string resultType, JsonValueKind expectedKind)
    {
        var value = resultType switch
        {
            "Int32" => JsonSerializer.SerializeToElement(42),
            "Decimal" => JsonSerializer.SerializeToElement(12.5m),
            "Boolean" => JsonSerializer.SerializeToElement(true),
            _ => throw new ArgumentOutOfRangeException(nameof(resultType))
        };
        var request = Request("{{ value }}", new Dictionary<string, JsonElement> { ["value"] = value }, resultType);

        var result = await Handler().EvaluateAsync(request);

        Assert.Equal(expectedKind, result.ValueKind);
        if (resultType == "Int32")
            Assert.Equal(42, result.GetInt32());
        else if (resultType == "Decimal")
            Assert.Equal(12.5m, result.GetDecimal());
        else
            Assert.True(result.GetBoolean());
    }

    [Theory]
    [InlineData("Object", JsonValueKind.Object)]
    [InlineData("Any", JsonValueKind.Array)]
    public async Task Parses_valid_structured_json_for_dynamic_result_types(string resultType, JsonValueKind expectedKind)
    {
        var source = resultType == "Object"
            ? "{\"name\":\"{{ name }}\",\"active\":true}"
            : "[1,{{ value }}]";
        var values = resultType == "Object"
            ? new Dictionary<string, JsonElement> { ["name"] = JsonSerializer.SerializeToElement("Ada") }
            : new Dictionary<string, JsonElement> { ["value"] = JsonSerializer.SerializeToElement(2) };
        var request = Request(source, values, resultType);

        var result = await Handler().EvaluateAsync(request);

        Assert.Equal(expectedKind, result.ValueKind);
        if (expectedKind == JsonValueKind.Object)
            Assert.Equal("Ada", result.GetProperty("name").GetString());
        else
            Assert.Equal(2, result[1].GetInt32());
    }

    public static TheoryData<string> LiteralMemberKeys => new()
    { "", "a.b", """quoted"key""", "single'key", """both"'key""", """back\slash""", "class", "日本語", "\n", "__proto__", "constructor" };

    [Theory]
    [MemberData(nameof(LiteralMemberKeys))]
    public async Task Inserted_literal_member_access_reads_the_exact_JSON_key_and_combines_parameters(string key)
    {
        var literal = JsonSerializer.Serialize(key, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var result = await Handler().EvaluateAsync(Request("{{ data[" + literal + "] | append: ':' | append: other }}",
            new Dictionary<string, JsonElement> { ["data"] = JsonSerializer.SerializeToElement(new Dictionary<string, string> { [key] = "selected" }),
                ["other"] = JsonSerializer.SerializeToElement("combined") }));
        Assert.Equal("selected:combined", result.GetString());
    }

    [Fact]
    public async Task Reference_looking_text_inside_a_raw_block_is_not_a_parameter_read()
    {
        var result = await Handler().EvaluateAsync(Request("{% raw %}{{ data }}{% endraw %}",
            new Dictionary<string, JsonElement> { ["data"] = JsonSerializer.SerializeToElement("selected") }));
        Assert.Equal("{{ data }}", result.GetString());
    }

    private static PortableLiquidExpressionHandler Handler() => new(new FluidParser());

    private static ExpressionEvaluationRequest Request(
        string source,
        IReadOnlyDictionary<string, JsonElement> values,
        string resultType = "String")
    {
        var bindings = values.ToDictionary(
            item => item.Key,
            item => (ExpressionParameterBinding)new LiteralExpressionParameterBinding(item.Value),
            StringComparer.Ordinal);
        var definition = new ExpressionDefinition(
            "Liquid",
            source,
            new TypeReference(resultType),
            bindings,
            JsonSerializer.SerializeToElement(new { }),
            ExpressionCapabilityProfiles.BindingReadonlyV1);
        return new ExpressionEvaluationRequest(definition, values, CancellationToken.None);
    }
}
