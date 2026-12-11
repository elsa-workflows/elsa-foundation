using Elsa3.Migration.Tooling.Report;

namespace Elsa3.Migration.Tests;

/// <summary>#6315: how an Elsa 4 compilation refusal's message is read for the report (spec 1237 Q14).</summary>
public sealed class CompileRefusalTextTests
{
    [Fact]
    public void Reads_a_leading_code_and_the_first_node_id_and_keeps_the_rest_as_it_is()
    {
        var (code, nodeId, text) = CompileRefusalText.Read("VF-AUTH-013: Activity node 'n2' (Acme.Step) has no 'Done' outcome; see node 'n3' and value 'a b'.");

        Assert.Equal(("VF-AUTH-013", "n2"), (code, nodeId));
        Assert.Equal("Activity node 'n2' (Acme.Step) has no 'Done' outcome; see node 'n3' and value 'a b'.", text);
    }

    [Fact]
    public void A_message_without_a_code_or_node_has_neither()
    {
        var (code, nodeId, text) = CompileRefusalText.Read("  Workflow output 'Total' must target a declared workflow variable.  ");

        Assert.Null(code);
        Assert.Null(nodeId);
        Assert.Equal("Workflow output 'Total' must target a declared workflow variable.", text);
    }

    [Theory]
    [InlineData("vf-act-014: lower case is not a code")]
    [InlineData("VF: one part is not a code")]
    [InlineData("Expected 'VF-ACT-014: x' here")]
    public void Only_a_leading_upper_case_dashed_code_is_a_code(string message) =>
        Assert.Null(CompileRefusalText.Read(message).Code);
}
