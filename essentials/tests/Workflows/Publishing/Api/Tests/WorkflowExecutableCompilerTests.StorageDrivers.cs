using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Values;
using Xunit;
using WorkflowArgumentState = Elsa.Workflows.Design.Core.Models.ArgumentState;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed partial class WorkflowExecutableCompilerTests
{
    private const string BlobDriver = "Acme.BlobStorageDriver";

    public enum StoredMember { WorkflowVariable, ContainerVariable, Input, Output }

    [Theory]
    [InlineData(StoredMember.WorkflowVariable, BlobDriver)]
    [InlineData(StoredMember.ContainerVariable, BlobDriver)]
    [InlineData(StoredMember.Input, BlobDriver)]
    [InlineData(StoredMember.Output, BlobDriver)]
    [InlineData(StoredMember.WorkflowVariable, WellKnownRuntimeDurableValueStorageDrivers.Memory)]
    [InlineData(StoredMember.ContainerVariable, WellKnownRuntimeDurableValueStorageDrivers.Memory)]
    [InlineData(StoredMember.Input, WellKnownRuntimeDurableValueStorageDrivers.Memory)]
    [InlineData(StoredMember.Output, WellKnownRuntimeDurableValueStorageDrivers.Memory)]
    public async Task A_member_publishes_with_the_storage_driver_it_names(StoredMember member, string driver)
    {
        var executable = await CompileWithDriverAsync(member, driver, new BlobStorageDriver());

        Assert.Equal(driver, member switch
        {
            StoredMember.WorkflowVariable => Assert.Single(executable.WorkflowVariables).StorageDriverKey,
            StoredMember.ContainerVariable => new RuntimeVariableDeclarationProjector().ProjectDeclarations(executable.RootActivity)["document"].StorageDriverKey,
            StoredMember.Input => Assert.Single(executable.InputContract!.Inputs).StorageDriverKey,
            _ => Assert.Single(executable.OutputStorageDrivers!, item => item.Key == "Document").Value
        });
        Assert.Contains(new RuntimeStorageDriverRequirement(driver), executable.StorageDriverRequirements);
    }

    [Theory]
    [InlineData(StoredMember.WorkflowVariable, "Workflow variable 'Document'")]
    [InlineData(StoredMember.ContainerVariable, "Variable 'Document' on activity node 'container'")]
    [InlineData(StoredMember.Input, "Workflow input 'Document'")]
    [InlineData(StoredMember.Output, "Workflow output 'Document'")]
    public async Task A_driver_the_host_has_not_registered_is_refused_by_member_and_driver(StoredMember member, string name)
    {
        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => CompileWithDriverAsync(member, BlobDriver));

        Assert.Contains($"VF-ACT-005: {name} uses storage driver '{BlobDriver}', which this host has not registered.", exception.Message);
        Assert.Contains("'elsa.json', 'elsa.memory'", exception.Message);
    }

    [Theory]
    [InlineData(StoredMember.WorkflowVariable)]
    [InlineData(StoredMember.ContainerVariable)]
    [InlineData(StoredMember.Input)]
    [InlineData(StoredMember.Output)]
    public async Task A_driver_that_does_not_store_the_type_is_refused(StoredMember member)
    {
        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => CompileWithDriverAsync(member, BlobDriver, new BlobStorageDriver("Int32")));

        Assert.Contains($"uses storage driver '{BlobDriver}', which does not store values of type 'String'", exception.Message);
    }

    [Theory]
    [InlineData(StoredMember.WorkflowVariable)]
    [InlineData(StoredMember.ContainerVariable)]
    [InlineData(StoredMember.Input)]
    [InlineData(StoredMember.Output)]
    public async Task The_storage_driver_is_part_of_the_artifact_identity_and_the_built_in_one_is_the_default(StoredMember member)
    {
        async Task<string> Hash(string? driver) => (await CompileWithDriverAsync(member, driver, new BlobStorageDriver())).Identity.ArtifactHash;

        var unnamed = await Hash(null);

        Assert.Equal(unnamed, await Hash(" "));
        Assert.Equal(unnamed, await Hash(WellKnownRuntimeDurableValueStorageDrivers.Json));
        Assert.NotEqual(unnamed, await Hash(BlobDriver));
        Assert.NotEqual(await Hash(BlobDriver), await Hash(WellKnownRuntimeDurableValueStorageDrivers.Memory));
    }

    [Fact]
    public async Task A_storage_driver_on_an_activity_input_is_refused()
    {
        var input = new WorkflowArgumentState("value", ArgumentValue.FromClr(JsonSerializer.SerializeToElement(19), "Literal"), null, null, BlobDriver, null);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => PlacedReusableCompiler(input).CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains($"names storage driver '{BlobDriver}'. Only a variable, or an input or output of a workflow or reusable activity, chooses a storage driver.", exception.Message);
    }

    [Theory]
    [InlineData(BlobDriver)]
    [InlineData(WellKnownRuntimeDurableValueStorageDrivers.Memory)]
    public async Task A_variable_that_records_its_assignments_cannot_keep_them_out_of_the_database(string driver)
    {
        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => CompileWithDriverAsync(StoredMember.WorkflowVariable, driver, captureAssignments: true, new BlobStorageDriver()));

        Assert.Contains($"VF-ACT-005: Workflow variable 'Document' captures its assignments, which would keep its values outside storage driver '{driver}'.", exception.Message);
    }

    private Task<WorkflowExecutable> CompileWithDriverAsync(StoredMember member, string? driver, params IRuntimeDurableValueStorageDriver[] registered) =>
        CompileWithDriverAsync(member, driver, captureAssignments: false, registered);

    private async Task<WorkflowExecutable> CompileWithDriverAsync(StoredMember member, string? driver, bool captureAssignments, params IRuntimeDurableValueStorageDriver[] registered)
    {
        var variable = new VariableDefinition("document", "Document", new("String"), driver, null) { CaptureAssignments = captureAssignments };
        var step = Node("consumer", Text("hello"));
        var version = WorkflowVersion(member == StoredMember.ContainerVariable ? SequenceNode("container", [step], [variable]) : step,
            variables: member == StoredMember.WorkflowVariable ? [variable] : []);
        version.State = member switch
        {
            StoredMember.Input => version.State! with { Inputs = [new("document", "Document", new("String"), driver, "Document", null, IsNullable: true)] },
            StoredMember.Output => version.State! with { Outputs = [new("document", "Document", new("String"), driver, "Document", null, IsNullable: true)] },
            _ => version.State
        };
        return await TestCompiler.Create(new FakeVersionStore(version), new FakeActivityVersionStore([_writeLineActivity, _sequenceActivity]),
            _activityStructureService, TestWellKnownTypeRegistry.Create(),
            storageDrivers: new RuntimeDurableValueStorageDriverRegistry([new JsonRuntimeDurableValueStorageDriver(), .. registered]))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));
    }

    /// <summary>A host's own driver. Publication asks it only what it stores.</summary>
    private sealed class BlobStorageDriver(params string[] storedTypes) : IRuntimeDurableValueStorageDriver
    {
        public string DriverKey => BlobDriver;
        public bool Stores(string typeAlias) => storedTypes.Length == 0 || storedTypes.Contains(typeAlias);
        public ValueTask<JsonElement> EncodeAsync(JsonElement value, RuntimeStoredValueContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<JsonElement> DecodeAsync(JsonElement encoding, RuntimeStoredValueContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
