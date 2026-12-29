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

    [Fact]
    public void A_contract_that_declares_everything_keeps_its_fingerprint()
    {
        var sensitive = new ActivityValuePolicy(true, true, true, "mask", ActivityValueLifecycle.Audit, ActivityValueStorage.External, "s3", "30d");
        var contract = new ActivityContract("test.activity", "2", "test", Json("{\"x\":1.0}"),
            [
                new("b", "B", new("String"), true, false, true, Json("\"é\""), sensitive, new Dictionary<string, string> { ["hint"] = "text" },
                    isCredential: true, connectionType: "smtp") { IsStructureInput = true },
                new("a", "A", new(ActivityInputVariableReference.TypeAlias), false, true, false, null, ActivityValuePolicy.Default)
                    { VariableReference = new(ActivityVariableAccess.ReadWrite, new("Int32")) }
            ],
            new ActivityResultContract(new("Order", CollectionKind.Array, Json("{\"type\":\"array\"}"), 3), true, sensitive,
                [
                    new("total", "$.total", new("Double"), true, ActivityValuePolicy.Default, ValueRepresentation.StructuredValue),
                    new("id", "$.id", new("String"), false, sensitive)
                ], ValueRepresentation.StructuredValue),
            ["Done", "Alternative"], new ActivityActivationRequirement("test", "execute"), SideEffectProfile.ReplaySafe, true, true, true);

        Pin("sha256:eba0432f31e87d7dee21fa162f745d57f185e25a53727bfa11bfdb8d00977aba", contract.SchemaFingerprint);
    }

    private static void Pin(string? expected, string actual) => Assert.True(expected == actual,
        $"First-stable hash freeze: an identity change requires an explicit migration decision. Expected={expected}; actual={actual}");

    private static JsonElement Json(string raw)
    {
        using var document = JsonDocument.Parse(raw);
        return document.RootElement.Clone();
    }
}
