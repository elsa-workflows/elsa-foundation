using Elsa3.Migration.Tests.Support;
using static Elsa3.Migration.Tests.Support.AcmeAssessment;

namespace Elsa3.Migration.Tests;

/// <summary>
/// A Set Variable activity whose value Elsa 3 declares as Object writes a typed variable: Elsa 3 converts the value to
/// the variable's type when it sets it, so the converted value is declared with the variable's type and Elsa 4 converts
/// it the same way.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class SetVariableTypedTargetTests
{
    [Theory]
    [InlineData("String", "return getTokens()[getClaimType()];")]
    [InlineData("Int32", "return getTokens().length;")]
    [InlineData("Boolean", "return getTokens()[getClaimType()] != null;")]
    public async Task A_typed_variable_set_from_a_script_value_declared_Object_publishes(string variableType, string script)
    {
        var variables = string.Join(",", Variable("t1", "Tokens", "Object"), Variable("c1", "ClaimType", "String"), Variable("v1", "Claim", variableType));

        var definition = await AssessAsync(SetVariable(variableType, script), variables);

        Assert.True(Published(definition), definition.GetRawText());
        Assert.Empty(Errors(definition));
    }
}
