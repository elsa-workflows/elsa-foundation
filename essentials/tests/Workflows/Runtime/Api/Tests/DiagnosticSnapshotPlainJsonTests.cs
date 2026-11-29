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
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("0")]
    [InlineData("42")]
    [InlineData("-7.250")]
    [InlineData("1E+400")]
    [InlineData("123456789012345678901234567890.000000001")]
    [InlineData("\"\"")]
    [InlineData("\"qa/composition/bulk-dispatch\"")]
    [InlineData("\"2026-11-29T10:15:30.1234567+01:00\"")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"z\":1,\"a\":null,\"m\":[1,\"two\",false,{\"x\":{}}]}")]
    [InlineData("{\"itemCount\":3,\"items\":[\"a\",\"b\",\"c\"],\"CustomOutput\":{\"testProp1\":\"v\"}}")]
    [InlineData("[[[[1]]]]")]
    public void Complete_tree_reads_back_as_the_value_written(string json)
    {
        var tree = Capture(json);

        Assert.True(DiagnosticSnapshotPlainJson.TryConvert(tree, out var plain));
        Assert.Equal(json, plain.GetRawText());
    }

    [Fact]
    public void Null_member_stays_apart_from_an_absent_member()
    {
        Assert.True(DiagnosticSnapshotPlainJson.TryConvert(Capture("{\"a\":null}"), out var withNull));
        Assert.True(DiagnosticSnapshotPlainJson.TryConvert(Capture("{}"), out var without));

        Assert.True(withNull.TryGetProperty("a", out var a));
        Assert.Equal(JsonValueKind.Null, a.ValueKind);
        Assert.False(without.TryGetProperty("a", out _));
    }

    [Fact]
    public void Duplicate_member_names_are_kept_in_order()
    {
        Assert.True(DiagnosticSnapshotPlainJson.TryConvert(Capture("{\"a\":1,\"a\":2}"), out var plain));

        Assert.Equal("{\"a\":1,\"a\":2}", plain.GetRawText());
    }

    [Fact]
    public void Non_ascii_text_reads_back_as_the_same_string()
    {
        Assert.True(DiagnosticSnapshotPlainJson.TryConvert(Capture("\"Zoë <&> 日本\""), out var plain));

        Assert.Equal("Zoë <&> 日本", plain.GetString());
    }

    [Fact]
    public void A_plain_dotnet_value_captured_by_the_factory_reads_back()
    {
        var tree = DefaultDiagnosticSnapshotFactory.Capture(new Dictionary<string, object?> { ["ShouldFault"] = true, ["Count"] = 3, ["When"] = null });

        Assert.True(DiagnosticSnapshotPlainJson.TryConvert(tree, out var plain));
        Assert.Equal("{\"ShouldFault\":true,\"Count\":3,\"When\":null}", plain.GetRawText());
    }

    public static TheoryData<string> IncompleteValues => new()
    {
        // A string over the string limit, at the root and nested two levels deep.
        "\"" + new string('x', 300) + "\"",
        "{\"a\":{\"b\":\"" + new string('x', 300) + "\"}}",
        // More members or items than the limits keep.
        "{" + string.Join(",", Enumerable.Range(0, 40).Select(i => $"\"p{i}\":{i}")) + "}",
        "{\"a\":{\"b\":[" + string.Join(",", Enumerable.Range(0, 40)) + "]}}",
        // Deeper than the depth limit.
        "[[[[[[[1]]]]]]]",
        // Over the total size budget, with every part individually small.
        "{\"a\":[" + string.Join(",", Enumerable.Range(0, 30).Select(_ => "\"" + new string('y', 250) + "\"")) + "]}",
        // A sensitive member name is redacted, nested two levels deep.
        "{\"a\":{\"token\":\"secret-value\"}}"
    };

    [Theory]
    [MemberData(nameof(IncompleteValues))]
    public void Incomplete_tree_is_refused(string json)
    {
        Assert.False(DiagnosticSnapshotPlainJson.TryConvert(Capture(json), out _));
    }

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

    private static JsonElement Capture(string json)
    {
        using var document = JsonDocument.Parse(json);
        return DefaultDiagnosticSnapshotFactory.Capture(document.RootElement.Clone(), limits: DiagnosticSnapshotLimits.Default);
    }
}
