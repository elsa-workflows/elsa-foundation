using System.Text.Json;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.ActivityExecutions;
using Xunit;

namespace Elsa.Workflows.Runtime.Api.Tests;

/// <summary>Spec 1249 SC-001 and SC-002: a complete tree reads back exactly; any loss marker refuses.</summary>
public sealed class DiagnosticSnapshotPlainJsonTests
{
    [Theory]
    [InlineData("{\"kind\":\"truncated\",\"reason\":\"max-depth\"}")]
    [InlineData("{\"kind\":\"redacted\",\"reason\":\"sensitive-name\"}")]
    [InlineData("{\"kind\":\"error\",\"reason\":\"snapshot-failed\"}")]
    [InlineData("{\"kind\":\"unsupported\",\"reason\":\"unsupported-json-kind\"}")]
    [InlineData("{\"kind\":\"reference\",\"referenceId\":\"r\"}")]
    [InlineData("{\"kind\":\"string\",\"preview\":\"ab\",\"length\":3,\"truncated\":true}")]
    [InlineData("{\"kind\":\"object\",\"properties\":[],\"truncated\":true}")]
    [InlineData("{\"kind\":\"array\",\"items\":[],\"itemCount\":1,\"truncated\":true}")]
    [InlineData("{\"kind\":\"array\",\"items\":[{\"kind\":\"number\",\"value\":1},{\"kind\":\"truncated\",\"reason\":\"max-array-items\",\"omittedCount\":3}]}")]
    [InlineData("{\"kind\":\"object\",\"properties\":[{\"name\":\"a\",\"value\":{\"kind\":\"object\",\"properties\":[{\"name\":\"b\",\"value\":{\"kind\":\"redacted\"}}]}}]}")]
    [InlineData("{\"kind\":\"number\"}")]
    [InlineData("{\"kind\":\"scalar\",\"value\":\"yes\"}")]
    [InlineData("{\"preview\":\"no kind\"}")]
    [InlineData("42")]
    public void Loss_markers_and_malformed_nodes_are_refused(string tree)
    {
        using var document = JsonDocument.Parse(tree);

        Assert.False(DiagnosticSnapshotPlainJson.TryConvert(document.RootElement, out _));
    }
}
