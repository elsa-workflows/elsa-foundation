using Elsa3.Migration.Tests.Support;
using static Elsa3.Migration.Tests.Support.AcmeAssessment;

namespace Elsa3.Migration.Tests;

/// <summary>
/// A script whose last statement returns on every path converts: it always gives a value, as a script that ends with a
/// plain return does.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class ScriptBranchReturnTests
{
    [Theory]
    [InlineData("const claim = getClaim(); if (claim && claim.name) { return claim.name } else { return false }")]
    [InlineData("const claim = getClaim(); if (!claim) { return null } else if (claim.name) { return claim.name } else { return false }")]
    [InlineData("const claim = getClaim(); try { return claim.name } catch (e) { return null }")]
    [InlineData("const claim = getClaim(); if (claim) { return claim.name } else { throw new Error('no claim') }")]
    public async Task A_script_whose_last_statement_returns_in_every_branch_publishes(string script)
    {
        var definition = await AssessAsync(SetVariable("Object", script), Variable("v1", "Claim", "Object"));

        Assert.True(Published(definition), definition.GetRawText());
        Assert.Empty(Errors(definition));
    }

    [Theory]
    [InlineData("const claim = getClaim(); if (claim) { return claim.name } else { var seen = true }")]
    [InlineData("const claim = getClaim(); if (claim) { return claim.name }")]
    public async Task A_script_with_a_branch_that_does_not_return_stays_refused(string script)
    {
        var definition = await AssessAsync(SetVariable("Object", script), Variable("v1", "Claim", "Object"));

        Assert.False(Published(definition));
        Assert.Equal("VF-IMP-006", Text(Assert.Single(Errors(definition)), "code"));
    }
}
