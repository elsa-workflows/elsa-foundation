using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Testing;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed partial class WorkflowExecutableHashContractTests
{
    private const string CurrentInputHashFixturePrefix = "runtime-current-null-policy/";
    private const string CurrentInputHashFreeze = "First-stable hash freeze: changes require an explicit identity/migration decision; S-9 Q11 verifies only the current canonical recipe.";

    // Old pins remain refusal controls. Current pins are independently generated from the three literal
    // compiler-hash-inputs.json preimages; the two historical aliases have the same current semantics.
    [Theory]
    [InlineData(false, "4d912a2edf11bcfac2851bd6d7e6710e709561f8d9bf16fdecb5152b5f5e5e78", "788acd9eb47d0fd3bbf34d380033705758f141b301823ba4c3fa66029c136c06", "nullable-v1")]
    [InlineData(false, "75ac6cf2f03223d24aed226394e95235f7e03875a4ba44b82b82b9a13e9add65", "788acd9eb47d0fd3bbf34d380033705758f141b301823ba4c3fa66029c136c06", "nullable-v2-alias")]
    [InlineData(true, "8626a4c3d081258946fb6917ff5185c3de89a592adf4d0ef5a56e21a11b3ab24", "95818d6351880576a5263aec5eaad6de684b82b2a8f90105eabc9740f4ac286a", "member-nullable")]
    public void Legacy_input_hashes_are_refused_and_current_pins_bind_value_policies(bool member, string oldPin, string newPin, string fixtureName)
    {
        var vector = CurrentInputHashVectors().Single(row => row.GetProperty("name").GetString() == CurrentInputHashFixturePrefix + fixtureName);
        Assert.True(vector.GetProperty("legacyPin").GetString() == oldPin && vector.GetProperty("sha256").GetString() == newPin,
            CurrentInputHashFreeze);
        Assert.Equal(member, vector.GetProperty("member").GetBoolean());
        var bindings = new Dictionary<string, RuntimeInputBinding>();
        if (member) bindings["value"] = new("value", new("String"), ValueProtectionPolicy.InstanceInline,
            RuntimeInputBindingSource.WorkflowRequestMember, selection: new RuntimeReadSelection(1, ["id"], RuntimeReadSelectionMode.DeferredFit),
            workflowRequest: new("input"));
        var root = new ExecutableNode("root", "root", "Test", "1", new RuntimeActivityDescriptor("test", "1", JsonSerializer.SerializeToElement(new { })),
            bindings, new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>());
        WorkflowExecutable Artifact(string hash, WorkflowValuePolicies? policies = null) => new(
            new("artifact", "definition", "version", "1", hash), root, new Dictionary<string, WorkflowExecutableResumeTarget>(), DateTimeOffset.UnixEpoch,
            new Dictionary<string, string>(), new(1, [new("input", new TypeReference(member ? "Any" : "String"), false)]), [], null, null,
            IncidentStrategyBuiltIns.FaultReference, null, null, policies);
        var old = Artifact("sha256:" + oldPin);
        Assert.False(_hasher.MatchesHash(old), CurrentInputHashFreeze);
        Assert.False(_hasher.MatchesHash(Artifact(old.Identity.ArtifactHash, new(true, false))), CurrentInputHashFreeze);
        Assert.True(Hash(old) == "sha256:" + newPin, CurrentInputHashFreeze);
        Assert.True(_hasher.MatchesHash(Artifact("sha256:" + newPin)), CurrentInputHashFreeze);
        foreach (var policies in new WorkflowValuePolicies[] { new(true, false), new(false, true), new(true, true) })
            Assert.False(_hasher.MatchesHash(Artifact("sha256:" + newPin, policies)), CurrentInputHashFreeze);
    }

    [Fact]
    public void Three_legacy_refusal_fixtures_have_two_current_semantic_preimages_and_pins()
    {
        var vectors = CurrentInputHashVectors();
        Assert.True(vectors.Count == 3, CurrentInputHashFreeze);
        Assert.True(vectors.Select(row => row.GetProperty("legacyPin").GetString()).Distinct(StringComparer.Ordinal).Count() == 3, CurrentInputHashFreeze);
        Assert.True(vectors.Select(row => row.GetProperty("canonical").GetString()).Distinct(StringComparer.Ordinal).Count() == 2, CurrentInputHashFreeze);
        Assert.True(vectors.Select(row => row.GetProperty("sha256").GetString()).Distinct(StringComparer.Ordinal).Count() == 2, CurrentInputHashFreeze);
        var aliases = vectors.Where(row => !row.GetProperty("member").GetBoolean()).ToArray();
        Assert.Equal(2, aliases.Length);
        Assert.True(aliases[0].GetProperty("canonical").GetString() == aliases[1].GetProperty("canonical").GetString(), CurrentInputHashFreeze);
    }

    private static IReadOnlyList<JsonElement> CurrentInputHashVectors()
    {
        using var stream = typeof(WorkflowExecutableHashContractTests).Assembly.GetManifestResourceStream("compiler-hash-vectors.json")!;
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.EnumerateArray()
            .Where(row => row.GetProperty("name").GetString()!.StartsWith(CurrentInputHashFixturePrefix, StringComparison.Ordinal))
            .Select(row => row.Clone()).ToArray();
    }

    [Fact]
    public void Each_policy_and_the_input_type_participate_in_identity()
    {
        var source = LegacyWorkflowHashFixture.Load();
        string Compute(WorkflowValuePolicies policies, WorkflowExecutableInputContract? contract = null) =>
            _hasher.ComputeHash(source.RootActivity, contract ?? source.InputContract!, source.Dependencies,
                source.PersistenceMode, source.WorkflowVariables, source.IncidentStrategy, policies);

        Assert.Equal(Hash(source), Compute(WorkflowValuePolicies.Off));
        var hashes = new[] { Compute(new()), Compute(new(true, false)), Compute(new(false, true)), Compute(new(true, true)) };
        Assert.Equal(4, hashes.Distinct(StringComparer.Ordinal).Count());
        var text = new WorkflowExecutableInputContract(1, [new("input", new TypeReference("String"), false)]);
        var number = new WorkflowExecutableInputContract(1, [new("input", new TypeReference("Int32"), false)]);
        Assert.NotEqual(Compute(new(), text), Compute(new(), number));
    }
}
