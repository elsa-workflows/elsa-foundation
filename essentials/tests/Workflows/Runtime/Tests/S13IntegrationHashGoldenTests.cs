using System.Text.Json;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class S13IntegrationHashGoldenTests
{
    public static IEnumerable<object[]> Vectors()
    {
        using var stream = typeof(S13IntegrationHashGoldenTests).Assembly.GetManifestResourceStream("s13-integration-hash-vectors.json")!;
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.EnumerateArray().Where(item => !item.GetProperty("family").GetString()!.StartsWith("template-", StringComparison.Ordinal))
            .Select(item => new object[] { item.Clone() }).ToArray();
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Contract_node_and_full_artifact_consumers_match_independent_pins(JsonElement vector)
    {
        var family = vector.GetProperty("family").GetString();
        if (family == "capability")
        {
            var mask = vector.GetProperty("mask").GetInt32();
            var contract = new ActivityContract("test.activity", "1", "test", Json("{\"x\":1.0}"), [],
                new ActivityResultContract(new ValueTypeDescriptor("Int32"), false, ActivityValuePolicy.Default, []), [],
                new ActivityActivationRequirement("test", "execute"), SideEffectProfile.External,
                (mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0);
            var node = new ExecutableNode("node", "authored", "test.activity", "1", "test", Json("{\"x\":1.0}"),
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), activityContract: contract);
            var hasher = new WorkflowExecutableHasher();
            Pin("sha256:" + vector.GetProperty("contract").GetProperty("sha256").GetString(), contract.SchemaFingerprint);
            Pin("sha256:" + vector.GetProperty("nodeSha256").GetString(), hasher.ComputeHash(node));
            Pin("sha256:" + vector.GetProperty("sha256").GetString(), hasher.ComputeHash(node, new(1, []), []));
        }
        else
        {
            var metadata = new Dictionary<string, string>();
            if (vector.GetProperty("value").GetString() is { } flag) metadata[vector.GetProperty("key").GetString()!] = flag;
            var node = new ExecutableNode("node", "authored", "test.activity", "1", "test", Json("{\"x\":1.0}"),
                new Dictionary<string, RuntimeInputBinding>(), metadata);
            var hasher = new WorkflowExecutableHasher();
            Pin("sha256:" + vector.GetProperty("nodeSha256").GetString(), hasher.ComputeHash(node));
            Pin("sha256:" + vector.GetProperty("sha256").GetString(), hasher.ComputeHash(node, new(1, []), []));
        }
    }

    private static void Pin(string? expected, string actual) => Assert.True(expected == actual,
        $"First-stable hash freeze: an identity change requires an explicit migration decision. Expected={expected}; actual={actual}");

    private static JsonElement Json(string raw)
    {
        using var document = JsonDocument.Parse(raw);
        return document.RootElement.Clone();
    }
}
