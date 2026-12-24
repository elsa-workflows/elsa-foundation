using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6433: a script that reaches a variable or an activity's output by a way the conversion does not see is refused at
/// import, for every script. It used to convert unchanged, and read something else, or failed, in Elsa 4.
/// </summary>
public sealed class Elsa3HiddenScriptReadTests
{
    [Theory]
    // 1. A generated accessor as a value.
    [InlineData("const read = getAcmeOrder; return read();", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("return [1].map(getAcmeOrder)[0];", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    // 2. A generated accessor with the name of a built-in function.
    [InlineData("return getCorrelationId();", Elsa3ImportDiagnosticCodes.AmbiguousReference)]
    // 3. getVariable as a value, and the global object.
    [InlineData("const g = getVariable; return g('AcmeOrder');", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("const set = setVariable; return 1;", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("return ['AcmeOrder'].map(getVariable)[0];", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("return globalThis.getVariable('AcmeOrder');", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("return globalThis.variables.AcmeOrder;", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("return Reflect.get(globalThis, 'getAcmeOrder')();", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("return (function () { return this.getAcmeOrder(); })();", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("return (function () { return this['get' + 'AcmeOrder'](); })();", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("return (function () { return this.variables.AcmeOrder; })();", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("const helper = { getAcmeOrder() { return 1; } }; return (function () { return this.getAcmeOrder(); })();", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    // 4. A var that kept the global of its name in Elsa 3.
    [InlineData("var variables; return variables.AcmeOrder;", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("if (true) { var getVariable; } return getVariable('AcmeOrder');", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("var getAcmeOrder = getAcmeOrder || function () { return null; }; return getAcmeOrder();", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("var setCorrelationId; setCorrelationId('new'); return 1;", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    // 5. Code built when the script runs.
    [InlineData("return [].map[\"con\" + \"structor\"](\"return get\" + \"AcmeOrder()\")();", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("return [].map[`constructor`]('return getAcmeOrder()')();", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("return (() => 1).constructor('return getAcmeOrder()')();", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("const build = (() => 1).constructor; return build('return getAcmeOrder()')();", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("const { constructor: build } = () => 1; return build('return getAcmeOrder()')();", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("const F = Function; return F('return getAcmeOrder()')();", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("return new Function('return getAcmeOrder()')();", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("const e = eval; return e('getAcmeOrder()');", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("const helper = { constructor: 1 }; return (() => 1).constructor('return getAcmeOrder()')();", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    // 6. An activity output accessor as a value.
    [InlineData("const f = getResultFromCall; return f();", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("return getResultFromCall();", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    public async Task A_read_the_conversion_does_not_see_is_refused(string script, string code)
    {
        var result = await ConvertAsync(script);

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(code, refusal.Code);
        Assert.NotNull(refusal.Guidance);
    }

    [Theory]
    [InlineData("return getAcmeOrder();")]
    [InlineData("return getVariable('AcmeOrder');")]
    [InlineData("return variables.AcmeOrder;")]
    [InlineData("return 'const read = getAcmeOrder; globalThis.variables';")]
    // The script's own members and names.
    [InlineData("const order = { getAcmeOrder() { return 1; }, total() { return this.getAcmeOrder(); } }; return order.total();")]
    [InlineData("class Order { getAcmeOrder() { return 1; } total() { return [1].map(() => this.getAcmeOrder())[0]; } } return new Order().total();")]
    [InlineData("return (function (variables) { return variables.length; })([1]);")]
    [InlineData("const globalThis = { variables: 1 }; return globalThis.variables;")]
    [InlineData("return (function () { var getAcmeOrder = () => 1; return getAcmeOrder(); })();")]
    // Questions about a type run no code.
    [InlineData("return [].constructor === Array;")]
    [InlineData("return (1).constructor.name;")]
    [InlineData("return (() => 1) instanceof Function;")]
    public async Task A_direct_read_and_the_scripts_own_names_still_convert(string script)
    {
        var result = await ConvertAsync(script);

        Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}")));
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(string script)
    {
        var call = Activity("call", "Elsa.WriteLine", ("text", Literal("x")));
        call.Name = "Call";
        return ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(
            Sequence("root", call, Activity("node", "Elsa.RunJavaScript", ("script", Literal(script)))),
            variables:
            [
                new Elsa3Variable { Id = "order", Name = "AcmeOrder", TypeName = "String" },
                new Elsa3Variable { Id = "correlation", Name = "CorrelationId", TypeName = "String" }
            ]));
    }
}
