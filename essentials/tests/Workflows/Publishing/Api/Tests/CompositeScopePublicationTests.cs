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
        Assert.Empty(noVariables.RootActivity.Structure!.ScopeDeclarations!);
        Assert.NotEqual(first.Identity.ArtifactHash, second.Identity.ArtifactHash);
    }

    [Fact]
    public void Workflow_and_closed_template_hashes_commit_scope_provenance_without_changing_absent_material()
    {
        var legacy = Node(new("example.scope", "1.0.0", PrivateStructure));
        var wire = JsonSerializer.SerializeToElement(legacy, Json);
        Assert.False(wire.GetProperty("structure").TryGetProperty("scopeDeclarations", out _));
        var reopened = wire.Deserialize<ExecutableNode>(Json)!;
        Assert.Null(reopened.Structure!.ScopeDeclarations);

        var empty = Node(legacy.Structure! with { ScopeDeclarations = [] });
        var type = new ValueTypeDescriptor("String");
        var declaration = new RuntimeVariableDeclaration("local", "Local", type, ValueProtectionPolicy.InstanceInline);
        var scoped = Node(legacy.Structure! with { ScopeDeclarations = [declaration] });
        var renamed = Node(legacy.Structure! with
        {
            ScopeDeclarations = [new RuntimeVariableDeclaration("local", "Renamed", type, declaration.Policy)]
        });
        var workflow = new Elsa.Workflows.Runtime.Services.Executables.WorkflowExecutableHasher();
        Assert.Equal(workflow.ComputeHash(legacy), workflow.ComputeHash(reopened));
        Assert.Equal(TemplateHash(legacy), TemplateHash(reopened));
        Assert.NotEqual(workflow.ComputeHash(legacy), workflow.ComputeHash(empty));
        Assert.NotEqual(TemplateHash(legacy), TemplateHash(empty));
        Assert.NotEqual(workflow.ComputeHash(scoped), workflow.ComputeHash(renamed));
        Assert.NotEqual(TemplateHash(scoped), TemplateHash(renamed));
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
