using System.Text.Json;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.Switch.Models;
using Elsa.Workflows.Design.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using SwitchActivity = Elsa.Activities.Switch.Activities.Switch;

namespace Elsa.Activities.Switch.Tests;

/// <summary>
/// Spec 1208 FR-031 and spec 1233: a Switch in <c>MatchAny</c> mode compiles with case bodies, keeps its mode when it is
/// remapped, and refuses the reserved label <c>Done</c> on a body and an unknown mode. The compile half of the removed
/// core's <c>SwitchMatchAnyTests</c>, restored as it was; its run half runs on the kernel host (#6801).
/// </summary>
public sealed class SwitchMatchAnyCompileTests
{
    [Fact]
    public void MatchAny_with_case_activities_compiles_and_remaps()
    {
        using var provider = StructureProvider();
        var handler = provider.GetServices<Elsa.Workflows.Design.Core.Contracts.IActivityStructureHandler>()
            .Single(item => item.Kind == SwitchActivity.StructureKind && item.SchemaVersion == SwitchActivity.StructureSchemaVersion);
        var branch = new ActivityNode("branch", "av-branch", [], []);
        var node = AuthoredSwitch(SwitchModes.MatchAny, new SwitchAuthoredCase("Approved", branch) { CaseId = "a" }, new SwitchAuthoredCase("Audit") { CaseId = "b" });

        var compiled = handler.CompileExecutableStructure(node);
        var remapped = handler.RemapExecutableStructure(compiled, new Dictionary<string, string> { ["branch"] = "placed-branch" });
        var structure = remapped.Payload.Deserialize<SwitchExecutableStructure>()!;
        Assert.True(structure.MatchesAny);
        Assert.Equal("placed-branch", structure.Cases.First().Activity);
    }


    [Theory]
    [InlineData("Done")]
    [InlineData("")]
    public void MatchAny_bodies_reject_reserved_Done_before_publication(string label)
    {
        using var provider = StructureProvider();
        var handler = provider.GetServices<Elsa.Workflows.Design.Core.Contracts.IActivityStructureHandler>()
            .Single(item => item.Kind == SwitchActivity.StructureKind && item.SchemaVersion == SwitchActivity.StructureSchemaVersion);
        var node = AuthoredSwitch(SwitchModes.MatchAny, new SwitchAuthoredCase(label, new ActivityNode("branch", "av", [], [])) { CaseId = "a" });
        Assert.Contains("reserved case label 'Done'", Assert.Throws<ArgumentException>(() => handler.CompileExecutableStructure(node)).Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(SwitchModes.MatchFirst)]
    [InlineData(SwitchModes.MatchAny)]
    public void Empty_cases_compile_in_every_mode_and_MatchAny_is_kept_in_the_executable_structure(string? mode)
    {
        using var provider = StructureProvider();
        var handler = provider.GetServices<Elsa.Workflows.Design.Core.Contracts.IActivityStructureHandler>()
            .Single(item => item.Kind == SwitchActivity.StructureKind && item.SchemaVersion == SwitchActivity.StructureSchemaVersion);

        var compiled = handler.CompileExecutableStructure(AuthoredSwitch(mode, new SwitchAuthoredCase("Approved") { CaseId = "a" }));

        var structure = compiled.Payload.Deserialize<SwitchExecutableStructure>()!;
        Assert.Equal(mode == SwitchModes.MatchAny, structure.MatchesAny);
    }

    [Fact]
    public void Remapping_the_executable_structure_keeps_MatchAny()
    {
        using var provider = StructureProvider();
        var handler = provider.GetServices<Elsa.Workflows.Design.Core.Contracts.IActivityStructureHandler>()
            .Single(item => item.Kind == SwitchActivity.StructureKind && item.SchemaVersion == SwitchActivity.StructureSchemaVersion);
        var compiled = handler.CompileExecutableStructure(AuthoredSwitch(SwitchModes.MatchAny, new SwitchAuthoredCase("Approved") { CaseId = "a" }));

        // A reusable activity body is remapped when it is placed; the mode must survive it.
        var remapped = handler.RemapExecutableStructure(compiled, new Dictionary<string, string> { ["unused"] = "placed-unused" });

        Assert.True(remapped.Payload.Deserialize<SwitchExecutableStructure>()!.MatchesAny);
    }

    [Fact]
    public void An_unknown_mode_is_refused_at_compile()
    {
        using var provider = StructureProvider();
        var handler = provider.GetServices<Elsa.Workflows.Design.Core.Contracts.IActivityStructureHandler>()
            .Single(item => item.Kind == SwitchActivity.StructureKind && item.SchemaVersion == SwitchActivity.StructureSchemaVersion);

        var error = Assert.Throws<ArgumentException>(() => handler.CompileExecutableStructure(AuthoredSwitch("MatchSome", new SwitchAuthoredCase("Approved") { CaseId = "a" })));

        Assert.Contains("'MatchSome'", error.Message, StringComparison.Ordinal);
    }

    private static ServiceProvider StructureProvider()
    {
        var services = new ServiceCollection();
        new ActivitiesControlFlowFeature().ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    private static ActivityNode AuthoredSwitch(string? mode, params SwitchAuthoredCase[] cases) =>
        new("switch", "av-switch", [], [],
            new ActivityNodeStructure(SwitchActivity.StructureKind, SwitchActivity.StructureSchemaVersion,
                JsonSerializer.SerializeToElement(new SwitchAuthoredStructure(cases, mode: mode), new JsonSerializerOptions(JsonSerializerDefaults.Web))));
}
