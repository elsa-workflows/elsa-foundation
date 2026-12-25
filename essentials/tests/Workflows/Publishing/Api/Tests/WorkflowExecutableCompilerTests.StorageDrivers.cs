using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Services;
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

    /// <summary>The driver keeps the activity's result as well as the variable, and the result has the type from before the conversion.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_captured_value_whose_own_type_the_variables_driver_does_not_store_is_refused(bool insideReusableActivity)
    {
        var exception = Assert.Throws<ArgumentException>(() => CaptureAmount(insideReusableActivity, null, "String"));

        Assert.Contains($"VF-ACT-005: The value that variable 'Document' captures from output 'amount' on activity node 'measure' uses storage driver '{BlobDriver}', " +
            "which does not store values of type 'Double'.", exception.Message);
        Assert.Equal(BlobDriver, Assert.Single(CaptureAmount(insideReusableActivity, null, "String", "Double")).Value.StorageDriverKey);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_storage_driver_on_an_activity_output_is_refused(bool insideReusableActivity)
    {
        var exception = Assert.Throws<ArgumentException>(() => CaptureAmount(insideReusableActivity, BlobDriver, "String", "Double"));

        Assert.Contains($"Output 'amount' on activity node 'measure' names storage driver '{BlobDriver}'. Only a variable, " +
            "or an input or output of a workflow or reusable activity, chooses a storage driver.", exception.Message);
    }

    /// <summary>Compiles the capture of an activity's number into a text variable that a host's driver keeps.</summary>
    private static IReadOnlyDictionary<string, RuntimeOutputCapture> CaptureAmount(bool insideReusableActivity, string? outputDriver, params string[] storedTypes)
    {
        var compiler = new RuntimeOutputCaptureCompiler(storageDrivers: new RuntimeDurableValueStorageDriverRegistry([new BlobStorageDriver(storedTypes)]));
        ActivityResultProjectionContract[] results = [new("amount", "$", new("Double"), isRequired: false, ActivityValuePolicy.Default)];
        WorkflowArgumentState[] outputs = [new("amount", ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new { referenceKey = "document", declaringScopeId = "workflow" }), "Variable"),
            null, null, outputDriver, null, new AuthoredValueConversionRequest())];
        return insideReusableActivity
            ? compiler.CompileGraphVariableOutputs("measure", results, outputs,
                [new("document", "Document", JsonSerializer.SerializeToElement(new { alias = "String", collectionKind = "Single" }), BlobDriver)], "placed")
            : compiler.CompileResultProjectionOutputs("measure", results, outputs, [new("document", "Document", new("String"), BlobDriver, null)]);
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
