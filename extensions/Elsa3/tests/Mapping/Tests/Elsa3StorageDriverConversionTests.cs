using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// An Elsa 3 storage driver becomes the Elsa 4 driver that keeps the value in the same place, on variables, inputs and
/// outputs, reusable workflow or not. The target host must register a custom driver, so each member on one is reported.
/// </summary>
public sealed class Elsa3StorageDriverConversionTests
{
    private const string InstanceDriver = "Elsa.Workflows.WorkflowInstanceStorageDriver, Elsa.Workflows.Core";
    private const string ObsoleteWorkflowDriver = "Elsa.Workflows.Services.WorkflowStorageDriver, Elsa.Workflows.Core";
    private const string MemoryDriver = "Elsa.Workflows.MemoryStorageDriver, Elsa.Workflows.Core";
    private const string CustomDriver = "Acme.BlobStorageDriver, Acme";
    private const string CustomKey = "Acme.BlobStorageDriver";

    public enum Member { Variable, Input, Output }

    [Theory]
    [InlineData(null, null)]
    [InlineData(" ", null)]
    [InlineData(InstanceDriver, null)]
    [InlineData("WorkflowInstanceStorageDriver", null)]
    [InlineData(ObsoleteWorkflowDriver, null)]
    [InlineData("WorkflowStorageDriver", null)]
    [InlineData(MemoryDriver, "elsa.memory")]
    [InlineData("Elsa.Workflows.MemoryStorageDriver, Elsa.Workflows.Core, Version=3.6.3.0, Culture=neutral, PublicKeyToken=null", "elsa.memory")]
    [InlineData("MemoryStorageDriver", "elsa.memory")]
    [InlineData($" {CustomDriver} ", CustomKey)]
    [InlineData("Acme.MemoryStorageDriver, Acme", "Acme.MemoryStorageDriver")]
    [InlineData("Acme.WorkflowInstanceStorageDriver, Acme", "Acme.WorkflowInstanceStorageDriver")]
    [InlineData("Acme.Driver`2[[System.String, System.Private.CoreLib],[Acme.Invoice, Acme]], Acme, Version=1.0.0.0", "Acme.Driver`2[[System.String, System.Private.CoreLib],[Acme.Invoice, Acme]]")]
    public void A_driver_type_names_an_Elsa_4_driver(string? driver, string? key) =>
        Assert.Equal(key, Elsa3StorageDrivers.KeyOf(driver));

    public static TheoryData<Member, bool, string, string?> Members()
    {
        var data = new TheoryData<Member, bool, string, string?>();
        foreach (var member in Enum.GetValues<Member>())
        foreach (var reusable in new[] { false, true })
        {
            data.Add(member, reusable, InstanceDriver, null);
            data.Add(member, reusable, ObsoleteWorkflowDriver, null);
            data.Add(member, reusable, MemoryDriver, "elsa.memory");
            data.Add(member, reusable, CustomDriver, CustomKey);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Members))]
    public async Task A_member_keeps_its_storage(Member member, bool reusable, string driver, string? key)
    {
        var result = await ConvertAsync(Definition(member, driver, reusable), reusable);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(key, Driver(result.Value!, member));
        if (reusable)
            Assert.Equal(key ?? "elsa.json", PublishedDriver(result.Value!, member));
        if (key == CustomKey)
            AssertRequired(result, $"{member}Name", "report", Path(member));
        else
            Assert.DoesNotContain(result.Diagnostics, IsStorageFinding);
    }

    [Theory]
    [InlineData(InstanceDriver, null)]
    [InlineData(MemoryDriver, "elsa.memory")]
    [InlineData(CustomDriver, CustomKey)]
    public async Task A_container_variable_keeps_its_storage(string driver, string? key)
    {
        var root = Sequence("root", Activity("write", "Elsa.WriteLine", ("text", Literal("hi"))));
        root.AdditionalProperties["variables"] = JsonSerializer.SerializeToElement(new[] { new { id = "local", name = "local", typeName = "String", storageDriverTypeName = driver } });

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var variable = Assert.Single(result.Value!.State.RootActivity!.Structure!.Payload.GetProperty("variables").EnumerateArray());
        Assert.Equal(key, variable.TryGetProperty("storageDriverType", out var stored) ? stored.GetString() : null);
        if (key == CustomKey)
            Assert.Equal("root", AssertRequired(result, "VariableName", "local").Metadata["ActivityNodeId"]);
        else
            Assert.DoesNotContain(result.Diagnostics, IsStorageFinding);
    }

    private static Elsa3MigrationDiagnostic AssertRequired(Elsa3MigrationResult<Elsa3ConvertedDefinition> result, string nameKey, string name, string? path = null)
    {
        var finding = Assert.Single(result.Diagnostics, IsStorageFinding);
        Assert.Equal(Elsa3ImportDiagnosticCodes.StorageDriverRequired, finding.Code);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Info, finding.Severity);
        if (path is not null)
            Assert.Equal(path, finding.Path);
        Assert.Equal(name, finding.Metadata[nameKey]);
        Assert.Equal(CustomDriver, finding.Metadata["StorageDriverType"]);
        Assert.Equal(CustomKey, finding.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.Contains($"'{CustomKey}'", finding.Guidance);
        Assert.Contains("docs/migration/elsa3-storage-drivers.md", finding.Guidance);
        return finding;
    }

    private static bool IsStorageFinding(Elsa3MigrationDiagnostic diagnostic) => diagnostic.Code.Contains("STORAGE", StringComparison.Ordinal);

    private static string Path(Member member) => member switch
    {
        Member.Variable => "$.variables[0]",
        Member.Input => "$.inputs[0]",
        _ => "$.outputs[0]"
    };

    private static string? Driver(Elsa3ConvertedDefinition converted, Member member) => member switch
    {
        Member.Variable => converted.State.Variables.Single(variable => variable.Name == "report").StorageDriverType,
        Member.Input => converted.State.Inputs.Single().StorageDriverType,
        _ => converted.State.Outputs.Single().StorageDriverType
    };

    /// <summary>The driver in what a reusable workflow is published with: its contract, or its graph for a variable.</summary>
    private static string? PublishedDriver(Elsa3ConvertedDefinition converted, Member member)
    {
        var contract = Elsa3ImportedActivityContract.Build(converted);
        return member switch
        {
            Member.Variable => Elsa3ReusableActivityImportMaterializer.BuildGraphManifest(converted).GetProperty("variables")[0].GetProperty("storageDriverKey").GetString(),
            Member.Input => contract.Inputs.Single().StorageDriverKey,
            _ => contract.Outputs.Single().StorageDriverKey
        };
    }

    private static Elsa3WorkflowDefinition Definition(Member member, string driver, bool reusable)
    {
        var root = Sequence("root", Activity("write", "Elsa.WriteLine", ("text", Literal("hi"))));
        var definition = member == Member.Variable
            ? ConversionServices.Definition(root, variables: [new Elsa3Variable { Id = "report", Name = "report", TypeName = "String", StorageDriverTypeName = driver }])
            : ConversionServices.Definition(root);
        var declared = new Elsa3WorkflowArgumentDefinition { Name = "report", Type = "String", StorageDriverType = driver };
        if (member == Member.Input)
            definition.Inputs = [declared];
        else if (member == Member.Output)
            definition.Outputs = [declared];
        if (reusable)
            definition.Options = new Elsa3WorkflowOptions { UsableAsActivity = true };
        return definition;
    }

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(Elsa3WorkflowDefinition definition, bool reusable) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(), definition, reusable);
}
