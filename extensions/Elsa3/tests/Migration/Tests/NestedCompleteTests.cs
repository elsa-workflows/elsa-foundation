using static Elsa3.Migration.Tests.Support.AcmeAssessment;

namespace Elsa3.Migration.Tests;

/// <summary>
/// A Complete below the root flowchart of a plain workflow. Elsa 3.6.3 ends the whole workflow there (the signal passes
/// every container up to the workflow), so it converts to Elsa 4 'finish' and publishes; it is not refused, and no
/// guidance asks the author to remove it, which would let the workflow go on where Elsa 3 ended.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class NestedCompleteTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Complete_inside_a_nested_container_converts_and_publishes(bool reusable)
    {
        const string nested = """
            { "id": "Inner", "nodeId": "Workflow1:Flowchart1:Inner", "name": "Inner", "type": "Elsa.Sequence", "version": 1, "variables": [],
              "activities": [{ "id": "Stop", "nodeId": "Workflow1:Flowchart1:Inner:Stop", "name": "Stop", "type": "Elsa.Complete", "version": 1 }] }
            """;

        var definition = await AssessAsync(nested, reusable: reusable);

        Assert.True(Published(definition), definition.GetRawText());
        Assert.Empty(Errors(definition));
    }
}
