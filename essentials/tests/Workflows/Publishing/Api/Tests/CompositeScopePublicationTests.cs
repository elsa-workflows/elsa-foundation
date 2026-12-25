using System.Text.Json;
using Elsa.Activities.Primitives.Activities;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed class CompositeScopePublicationTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonElement PrivateStructure = JsonSerializer.SerializeToElement(new { variables = new { privateData = "kept" } }, Json);

    [Fact]
    public async Task Publication_keeps_module_payload_and_compiles_only_the_handler_declarations()
    {
        var first = await Compile("initial");
        var second = await Compile("changed");
        var noVariables = await Compile(null);

        foreach (var executable in new[] { first, second, noVariables })
            Assert.Equal("kept", executable.RootActivity.Structure!.Payload.GetProperty("variables").GetProperty("privateData").GetString());

        var declaration = Assert.Single(first.RootActivity.Structure!.ScopeDeclarations!);
        Assert.Equal("local", declaration.VariableKey);
        Assert.Equal("Local", declaration.Name);
        Assert.Equal("String", declaration.Type.Alias);
        Assert.Equal("initial", declaration.InitialBinding!.Literal!.InlineValue!.Value.GetString());
        Assert.Null(noVariables.RootActivity.Structure!.ScopeDeclarations);
        Assert.NotEqual(first.Identity.ArtifactHash, second.Identity.ArtifactHash);
    }

    [Fact]
    public void Workflow_and_closed_template_hashes_commit_scope_provenance_without_changing_absent_material()
    {
        var undeclared = Node(new("example.scope", "1.0.0", PrivateStructure));
        var wire = JsonSerializer.SerializeToElement(undeclared, Json);
        Assert.False(wire.GetProperty("structure").TryGetProperty("scopeDeclarations", out _));
        var reopened = wire.Deserialize<ExecutableNode>(Json)!;
        Assert.Null(reopened.Structure!.ScopeDeclarations);

        var empty = Node(undeclared.Structure! with { ScopeDeclarations = [] });
        var type = new ValueTypeDescriptor("String");
        var declaration = new RuntimeVariableDeclaration("local", "Local", type, ValueProtectionPolicy.InstanceInline);
        var scoped = Node(undeclared.Structure! with { ScopeDeclarations = [declaration] });
        var renamed = Node(undeclared.Structure! with
        {
            ScopeDeclarations = [new RuntimeVariableDeclaration("local", "Renamed", type, declaration.Policy)]
        });
        var workflow = new Elsa.Workflows.Runtime.Services.Executables.WorkflowExecutableHasher();
        var inputContract = new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion, []);
        string Behavior(ExecutableNode root) => workflow.ComputeHash(root, inputContract, []);

        // The omitted-field material was hashed on main 916d0ee2 before scopeDeclarations existed.
        Assert.Equal("sha256:928a6fdb0eec6fae20d6c2086c8f401b2f67b35c2e1bfd5ba45e24398992b19f", workflow.ComputeHash(reopened));
        Assert.Equal("sha256:77694bef1fa2c07dae38c4184e6bd38f93f13fa902be0cbf99e1ad93a32d1eef", Behavior(reopened));
        Assert.Equal("sha256:7c053a9c5e2cc16970517314b2237af59fe07456fd50058f9ffbfdb751a649f8", TemplateHash(reopened));

        foreach (var hash in new Func<ExecutableNode, string>[] { workflow.ComputeHash, Behavior, TemplateHash })
        {
            Assert.Equal(hash(undeclared), hash(reopened));
            Assert.NotEqual(hash(undeclared), hash(empty));
            Assert.NotEqual(hash(empty), hash(scoped));
            Assert.NotEqual(hash(scoped), hash(renamed));
        }
    }

    private static Task<WorkflowExecutable> Compile(string? initial)
    {
        var node = SecretBindingCompilerFixture.Node(typeof(WriteLine),
            new ArgumentState("text", ArgumentValue.FromClr("root", "Literal"), null, null, null, null));
        return SecretBindingCompilerFixture.CompileAsync(node, [typeof(WriteLine)], structures: new ModuleStructure(initial));
    }

    private static ExecutableNode Node(ExecutableActivityStructure structure) =>
        new("node", "node", "example.scope", "1.0.0", "example.scope", JsonSerializer.SerializeToElement(new { }),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), structure: structure);

    private static string TemplateHash(ExecutableNode root) => ActivityTemplateHasher.Compute(root,
        new Dictionary<string, WorkflowExecutableResumeTarget>(), [], [], [], [], "compiler", new Dictionary<string, string>());

    private sealed class ModuleStructure(string? initial) : IActivityStructureService
    {
        public IReadOnlyCollection<ActivityChildProjection> ProjectChildren(ActivityNode activity) => [];
        public IReadOnlyCollection<VariableDefinition> ProjectScopedVariables(ActivityNode activity) => initial is null ? [] :
            [new("local", "Local", new("String"), null, ArgumentValue.FromClr(initial, "Literal"))];
        public bool SupportsScopedVariables(ActivityNode activity) => true;
        public ActivityNode ReplaceChildren(ActivityNode activity, IReadOnlyCollection<ActivityChildProjection> childProjections) => activity;
        public ActivityNodeStructure? CompileExecutableStructure(ActivityNode activity) => new("example.scope", "1.0.0", PrivateStructure);
    }
}
