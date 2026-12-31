using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Services;
using Elsa.Expressions.Liquid;
using Elsa.Expressions.Liquid.Services;
using Fluid;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Expressions.Tests;

/// <summary>
/// Spec 1222 FR-001, FR-008, FR-014: publish reads a script's variable reads by parsing it, never by regular expression.
/// A literal name is pinned; a computed or opaque read sets the fallback marker.
/// </summary>
public sealed class ScriptVariableReadAnalyzerTests
{
    private readonly JavaScriptVariableReadAnalyzer _javaScript = new();
    private readonly LiquidVariableReadAnalyzer _liquid = new(new FluidParser());

    [Fact]
    public void Both_features_register_their_analyzer()
    {
        var services = new ServiceCollection();
        new JavaScriptFeature().ConfigureServices(services);
        new LiquidExpressionsFeature().ConfigureServices(services);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Equal(
            ["JavaScript", "Liquid"],
            scope.ServiceProvider.GetServices<IScriptVariableReadAnalyzer>().Select(analyzer => analyzer.Language).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("variables.order.total")]
    [InlineData("variables['order']")]
    [InlineData("getVariable('order')")]
    [InlineData("getVariable(\"order\").total + 1")]
    public void Each_literal_form_is_a_literal_read(string source)
    {
        var analysis = _javaScript.Analyze(source)!;

        Assert.Equal(["order"], analysis.LiteralNames);
        Assert.False(analysis.HasComputedRead);
    }

    [Theory]
    [InlineData("variables[key]")]
    [InlineData("getVariable(name)")]
    [InlineData("getVariable('or' + 'der')")]
    [InlineData("(() => { const v = variables; return v.order; })()")]
    [InlineData("Object.keys(variables).length")]
    [InlineData("({ ...variables }).order")]
    [InlineData("[1].map(getVariable)")]
    [InlineData("(() => { const variables = { order: 1 }; return variables.order; })()")]
    [InlineData("({ variables }).variables")]
    public void A_computed_or_opaque_read_sets_the_fallback(string source)
    {
        Assert.True(_javaScript.Analyze(source)!.HasComputedRead);
    }

    [Theory]
    [InlineData("args.variables")]
    [InlineData("({ variables: 1 }).variables")]
    [InlineData("args.order.getVariable")]
    [InlineData("'variables.order'")]
    [InlineData("// variables.order\n1")]
    public void Names_and_text_that_only_look_like_reads_are_not_reads(string source)
    {
        var analysis = _javaScript.Analyze(source)!;

        Assert.Empty(analysis.LiteralNames);
        Assert.False(analysis.HasComputedRead);
    }

    [Theory]
    [InlineData("[{ x: 1 }].map(function (variables) { return variables.x; })[0]")]
    [InlineData("[{ x: 1 }].map(variables => variables.x)[0]")]
    [InlineData("(() => { const { variables } = { variables: { x: 1 } }; return variables.x + getVariable('y'); })()")]
    [InlineData("(() => { function getVariable(n) { return n; } return getVariable('x'); })()")]
    public void A_script_that_declares_the_root_pins_nothing_and_reads_through_the_lookup(string source)
    {
        // Its variables.x reads its own local, so it must not be refused at publish as an unknown workflow variable.
        var analysis = _javaScript.Analyze(source)!;

        Assert.Empty(analysis.LiteralNames);
        Assert.True(analysis.HasComputedRead);
    }

    [Theory]
    [InlineData("globalThis.variables.order")]
    [InlineData("this.getVariable('order')")]
    [InlineData("globalThis['variables'].order")]
    [InlineData("(new (class { v = variables })()).v.order")]
    public void The_root_reached_through_another_object_is_an_opaque_read(string source)
    {
        Assert.True(_javaScript.Analyze(source)!.HasComputedRead);
    }

    [Fact]
    public void Literal_and_computed_reads_are_reported_together()
    {
        var analysis = _javaScript.Analyze("variables.order.total + variables[key] + getVariable('customer').name + variables.order.tax")!;

        Assert.Equal(["order", "customer"], analysis.LiteralNames);
        Assert.True(analysis.HasComputedRead);
    }

    [Fact]
    public void A_script_body_parses_with_a_top_level_return()
    {
        var analysis = _javaScript.Analyze("const total = variables.order.total;\nreturn total;", scriptBody: true)!;

        Assert.Equal(["order"], analysis.LiteralNames);
    }

    [Fact]
    public void Source_that_does_not_parse_is_left_to_the_expression_validation()
    {
        Assert.Null(_javaScript.Analyze("variables.order +"));
    }

    [Fact]
    public void A_call_to_a_host_function_declared_as_reading_variables_is_an_opaque_read()
    {
        // FR-008, T023: the function reads variables the script does not name, so publish sets the fallback marker.
        var services = new ServiceCollection();
        new JavaScriptFeature().ConfigureServices(services);
        services.AddSingleton(new JavaScriptHostFunctionDeclaration("acme.lookupRate", _ => default, ReadsVariables: true));
        services.AddSingleton(new JavaScriptHostFunctionDeclaration("acme.formatRate", _ => default));
        foreach (var builtIn in JavaScriptBuiltInFunctions.Names)
            services.AddSingleton(new JavaScriptHostFunctionDeclaration(builtIn, _ => default));
        using var provider = services.BuildServiceProvider();
        var analyzer = provider.GetServices<IScriptVariableReadAnalyzer>().Single(candidate => candidate.Language == "JavaScript");

        // A host function is called as namespace.member (spec 1223 FR-027).
        Assert.True(analyzer.Analyze("acme.lookupRate('eu') * 2")!.HasComputedRead);
        Assert.False(analyzer.Analyze("acme.formatRate(2)")!.HasComputedRead);
        Assert.False(analyzer.Analyze("acme['lookupRate']")!.HasComputedRead);
    }

    [Theory]
    [InlineData("newGuid()")]
    [InlineData("parseGuid(variables.id) + newShortGuid()")]
    [InlineData("stringToBase64(variables.name)")]
    public void Calling_a_built_in_adds_no_fallback_read_marker(string source)
    {
        // Spec 1223 FR-029: the built-ins read no variables.
        var analysis = _javaScript.Analyze(source)!;

        Assert.False(analysis.HasComputedRead);
    }

    [Theory]
    [InlineData("const copy = deepClone(variables.order); copy.items.push(3); copy.customer.name = 'Bob'; return copy;", true)]
    [InlineData("(() => { const copy = deepClone(variables.order); copy.items.push(3); return copy; })()", false)]
    public void A_value_passed_to_deepClone_does_not_escape(string source, bool scriptBody)
    {
        // Issue #6215: the built-in gets a JSON copy, so changing what it returns cannot change the variable.
        var analysis = _javaScript.Analyze(source, scriptBody)!;

        Assert.Equal(["order"], analysis.LiteralNames);
        Assert.False(analysis.HasComputedRead);
        Assert.Empty(analysis.Writes);
        Assert.Empty(analysis.Escapes);
        Assert.False(analysis.HasComputedWrite);
    }

    [Theory]
    // The script's own function of that name hides the built-in and can change its argument.
    [InlineData("function deepClone(o) { o.items.push(3); return o; } deepClone(variables.order); return 1;")]
    // Copying the argument runs the script's toJSON, which can change it (here: pop the variable's array).
    [InlineData("Array.prototype.toJSON = Array.prototype.pop; deepClone(variables.order); return 1;")]
    public void A_value_passed_to_deepClone_escapes_when_the_script_can_run_code_on_it(string source)
    {
        var analysis = _javaScript.Analyze(source, scriptBody: true)!;

        Assert.Equal(["order"], analysis.Escapes);
        // Nothing else marks the script opaque: the escape alone puts the variable in the may-write set.
        Assert.False(analysis.HasComputedWrite);
    }

    [Theory]
    [InlineData("{{ variables.order.total }}", "order", false)]
    [InlineData("{{ variables['order'] }}", "order", false)]
    [InlineData("{% if variables.order %}x{% endif %}", "order", false)]
    [InlineData("{{ variables[key] }}", null, true)]
    [InlineData("{% for v in variables %}{{ v }}{% endfor %}", null, true)]
    [InlineData("{{ order.variables }}", null, false)]
    [InlineData("{% assign variables = order %}{{ variables.total }}", null, true)]
    public void Liquid_reads_are_parsed_from_the_template(string template, string? literal, bool computed)
    {
        var analysis = _liquid.Analyze(template)!;

        Assert.Equal(literal is null ? [] : [literal], analysis.LiteralNames);
        Assert.Equal(computed, analysis.HasComputedRead);
    }

    [Theory]
    [InlineData("return variables.order;", true)]
    [InlineData("return variables[args.key];", true)]
    [InlineData("return getVariable(args.key);", true)]
    [InlineData("setVariable('order', 1);", true)]
    [InlineData("const roots = [variables]; return roots;", true)]
    [InlineData("return globalThis.variables;", true)]
    [InlineData("return this['getVariable'];", true)]
    [InlineData("const variables = 1; return variables;", true)]
    [InlineData("let sum = 0; for (let i = 0; i < args.items.length; i++) sum += args.items[i]; return sum;", false)]
    [InlineData("return args.map[args.key];", false)]
    [InlineData("return this;", false)]
    [InlineData("return eval('1');", false)]
    [InlineData("return { variables: 1 }.variables;", false)]
    public void A_script_names_a_variable_root_only_where_it_says_one(string source, bool names)
    {
        // #5888: the computed flags also cover opaque reaches that name no root; this flag does not.
        Assert.Equal(names, _javaScript.Analyze(source, scriptBody: true)!.NamesVariableRoot);
    }
}
