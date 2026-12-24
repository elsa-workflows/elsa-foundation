using Elsa.Workflows.Testing;
using Elsa.Workflows.Runtime.Core.Attributes;
using System.Reflection;
using System.Text.Json;
using Elsa.Workflows.Publishing.Handlers;
using Elsa.Workflows.Publishing.Services;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Primitives;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Runtime.Contracts;
using Elsa.Activities.Runtime.Core.Abstractions;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Flowchart;
using Elsa.Activities.Flowchart.Models;
using Elsa.Activities.Scheduling;
using Elsa.Activities.Scheduling.Activities;
using Elsa.Activities.Sequence;
using Elsa.Activities.Sequence.Models;
using Elsa.Events;
using Elsa.Events.Core.Contracts;
using Elsa.Serialization.Core;
using Elsa.Serialization.Testing;
using Elsa.Tasks.Core;
using Elsa.Primitives.Entities;
using Elsa.Primitives.Models;
using Elsa.Primitives.Persistence;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Validations.Core.Exceptions;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Events;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.Services.ActivityExecutions;
using Elsa.Workflows.Runtime.Services.Checkpoints;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Executions;
using Elsa.Workflows.Runtime.Services.Incidents;
using Elsa.Workflows.Runtime.Services.Values;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ArgumentValue = Elsa.Expressions.Core.Models.ArgumentValue;
using DesignActivityContract = Elsa.Activities.Design.Core.Models.ActivityContract;
using DesignActivityInputContract = Elsa.Activities.Design.Core.Models.ActivityInputContract;
using WorkflowArgumentState = Elsa.Workflows.Design.Core.Models.ArgumentState;
using SequenceActivity = Elsa.Activities.Sequence.Activities.Sequence;
using FlowchartActivity = Elsa.Activities.Flowchart.Activities.Flowchart;
using CronActivity = Elsa.Activities.Scheduling.Activities.Cron;
using EventActivity = Elsa.Activities.Primitives.Activities.Event;
using TimerActivity = Elsa.Activities.Scheduling.Activities.Timer;
using WorkflowExecutableHasher = Elsa.Workflows.Publishing.Services.WorkflowExecutableHasher;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed partial class WorkflowExecutableCompilerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Workflow_input_or_output_with_custom_storage_driver_is_refused(bool isInput)
    {
        var driver = new OpaqueOutputStorageDriver();
        var version = WorkflowVersion(Node("consumer", Text("hello")));
        version.State = isInput
            ? version.State! with { Inputs = [new("input-key", "document", new("String"), driver.DriverKey, "Document", null, true)] }
            : version.State! with { Outputs = [new("output-key", "report", new("String"), driver.DriverKey, "Report", null, true)] };
        var compiler = TestCompiler.Create(
            new FakeVersionStore(version),
            new FakeActivityVersionStore([_writeLineActivity]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create(),
            storageDrivers: new RuntimeDurableValueStorageDriverRegistry([new JsonRuntimeDurableValueStorageDriver(), driver]));

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains(isInput ? "input 'document'" : "output 'report'", exception.Message, StringComparison.Ordinal);
        Assert.Contains(driver.DriverKey, exception.Message, StringComparison.Ordinal);
        // One refusal for both sides' fix of this (#5698, #6369): the coded one, which the Elsa 3 migration report reads.
        Assert.StartsWith("VF-ACT-005: ", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not implemented for them yet", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("elsa.json")]
    public async Task Workflow_inputs_and_outputs_accept_default_storage(string? driver)
    {
        var version = WorkflowVersion(Node("consumer", Text("hello")));
        version.State = version.State! with
        {
            Inputs = [new("input-key", "document", new("String"), driver, "Document", null, true)],
            Outputs = [new("output-key", "report", new("String"), driver, "Report", null, true)]
        };

        var executable = await Compiler(version).CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.NotNull(executable.InputContract);
        Assert.Single(executable.InputContract.Inputs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Workflow_and_container_variables_refuse_custom_storage_drivers(bool workflowScope)
    {
        var variable = new Elsa.Expressions.Core.Models.VariableDefinition("document", "Document", new("String"), "Acme.BlobStorageDriver", null);
        var root = workflowScope
            ? Node("consumer", Text("hello"))
            : SequenceNode("container", [Node("consumer", Text("hello"))], [variable]);
        var version = WorkflowVersion(root, variables: workflowScope ? [variable] : []);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => Compiler(version).CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("VF-ACT-005", exception.Message, StringComparison.Ordinal);
        Assert.Contains("document", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Acme.BlobStorageDriver", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not implemented for them yet", exception.Message, StringComparison.Ordinal);
    }

    // Studio's JSON editor saves an Object variable's default as JSON text under the Object syntax (#3190); the
    // variable starts as that structured value. The same text under the Literal syntax stays a string.
    [Theory]
    [InlineData("Object", JsonValueKind.Object)]
    [InlineData("Literal", JsonValueKind.String)]
    public async Task An_object_variable_default_starts_as_structured_json_only_under_the_object_syntax(string syntax, JsonValueKind expectedKind)
    {
        const string json = "{\"a\":1,\"items\":[\"x\",{\"b\":true}]}";
        var variable = new Elsa.Expressions.Core.Models.VariableDefinition("payload", "Payload", new("Object"), null,
            new ArgumentValue(JsonSerializer.SerializeToElement(json), syntax));
        var version = WorkflowVersion(Node("consumer", Text("hello")), variables: [variable]);

        var executable = await Compiler(version).CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var declaration = Assert.Single(executable.WorkflowVariables);
        var initial = Assert.IsType<RuntimeInputBinding>(declaration.InitialBinding);
        Assert.Equal(RuntimeInputBindingSource.Literal, initial.Source);
        // The Object type reads as Any (spec 1228 FR-018).
        Assert.Equal(Elsa.Primitives.Models.TypeAliasConvention.AnyAlias, initial.TargetType.Alias);
        var value = initial.Literal!.InlineValue!.Value;
        Assert.Equal(expectedKind, value.ValueKind);
        if (value.ValueKind == JsonValueKind.Object)
            Assert.Equal(json, value.GetRawText());
        else
            Assert.Equal(json, value.GetString());
    }

    [Fact]
    public void Reusable_body_container_variables_refuse_custom_storage_drivers()
    {
        IActivityTemplateInputBindingCompiler compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var variable = new Elsa.Expressions.Core.Models.VariableDefinition("document", "Document", new("String"), "Acme.BlobStorageDriver", null);

        var exception = Assert.Throws<ArgumentException>(() => compiler.CompileGraphVariables("container", [variable]));

        Assert.Contains("VF-ACT-005", exception.Message, StringComparison.Ordinal);
        Assert.Contains("container", exception.Message, StringComparison.Ordinal);
        Assert.Contains("document", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Acme.BlobStorageDriver", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not implemented for them yet", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Source_authority_revision_changes_with_the_actual_transient_candidate_under_the_same_source_ids()
    {
        var version = WorkflowVersion(Node("consumer", Text("first")));
        var versions = new FakeActivityVersionStore([_writeLineActivity]);
        var authority = new ObservingDataAuthority(TestCompiler.SourceAuthority(versions, _activityStructureService));
        var compiler = TestCompiler.Create(new FakeVersionStore(version), versions, _activityStructureService,
            TestWellKnownTypeRegistry.Create(), dataSelectionAnalyzer: authority);
        var request = NewRequest(DateTimeOffset.UtcNow);
        var first = new WorkflowExecutableCompileSource("definition-1", "version-1", "1.0.0", version.State!,
            "WorkflowDraftSnapshot", "same-snapshot", "1.0.0");
        await compiler.CompileAsync(request with { Source = first });
        var changed = first with { State = WorkflowVersion(Node("consumer", Text("second"))).State! };
        await compiler.CompileAsync(request with { Source = changed });
        Assert.Equal(2, authority.Revisions.Count);
        Assert.NotEqual(authority.Revisions[0], authority.Revisions[1]);
    }

    [Fact]
    public async Task A_source_authority_response_for_another_candidate_is_refused_before_metadata_enrichment()
    {
        var version = WorkflowVersion(Node("consumer", Text("first")));
        var versions = new FakeActivityVersionStore([_writeLineActivity]);
        var authority = new ObservingDataAuthority(TestCompiler.SourceAuthority(versions, _activityStructureService)) { ReplaceRevision = true };
        var compiler = TestCompiler.Create(new FakeVersionStore(version), versions, _activityStructureService,
            TestWellKnownTypeRegistry.Create(), dataSelectionAnalyzer: authority);
        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());
        Assert.IsType<InvalidOperationException>(exception.InnerException);
        Assert.Contains("actual workflow candidate", exception.Message);
    }

    [Fact]
    public async Task Declared_input_literal_default_and_nullability_are_projected_into_the_executable_contract()
    {
        var version = WorkflowVersion(Node("consumer", Text("first")));
        version.State = version.State! with
        {
            Inputs = [new InputDefinition(
                "input-1",
                "Greeting",
                new TypeReference("String"),
                null,
                "Greeting",
                null,
                IsNullable: true,
                IsRequired: false,
                DefaultValue: JsonSerializer.SerializeToElement("hello"),
                DefaultSyntax: "Literal")]
        };
        var versions = new FakeActivityVersionStore([_writeLineActivity]);
        var compiler = TestCompiler.Create(new FakeVersionStore(version), versions, _activityStructureService,
            TestWellKnownTypeRegistry.Create());

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var input = Assert.Single(executable.InputContract!.Inputs);
        Assert.True(input.IsNullable);
        Assert.False(input.IsRequired);
        Assert.Equal("hello", input.DefaultValue!.Value.GetString());
    }

    [Fact]
    public async Task Workflow_input_on_a_storage_driver_other_than_elsa_json_is_refused()
    {
        var version = WorkflowVersion(Node("consumer", Text("first")));
        version.State = version.State! with
        {
            Inputs = [new InputDefinition("input-1", "Document", new TypeReference("String"), "Acme.BlobStorageDriver",
                "Document", null, IsNullable: true)]
        };

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => CompileAsync(version));

        Assert.IsType<ArgumentException>(exception.InnerException);
        Assert.StartsWith("VF-ACT-005: Workflow input 'Document' uses storage driver 'Acme.BlobStorageDriver'.", exception.Message);
    }

    [Fact]
    public async Task Workflow_output_on_a_storage_driver_other_than_elsa_json_is_refused()
    {
        var version = WorkflowVersion(Node("consumer", Text("first")));
        version.State = version.State! with
        {
            Outputs = [new OutputDefinition("output-1", "Report", new TypeReference("String"), "Acme.BlobStorageDriver",
                "Report", null, IsNullable: true)]
        };

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => CompileAsync(version));

        Assert.StartsWith("VF-ACT-005: Workflow output 'Report' uses storage driver 'Acme.BlobStorageDriver'.", exception.Message);
    }

    [Fact]
    public async Task Workflow_variable_on_a_storage_driver_other_than_elsa_json_is_refused()
    {
        var version = WorkflowVersion(Node("consumer", Text("first")));
        version.State = version.State! with
        {
            Variables = [new Elsa.Expressions.Core.Models.VariableDefinition("var-draft", "Draft", new("String"), "Acme.BlobStorageDriver", null)]
        };

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => CompileAsync(version));

        Assert.Contains("VF-ACT-005: Variable 'var-draft'", exception.Message);
        Assert.Contains("uses storage driver 'Acme.BlobStorageDriver'", exception.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("elsa.json")]
    public async Task Workflow_inputs_and_outputs_on_the_built_in_driver_compile(string? storageDriverType)
    {
        var version = WorkflowVersion(Node("consumer", Text("first")));
        version.State = version.State! with
        {
            Inputs = [new InputDefinition("input-1", "Document", new TypeReference("String"), storageDriverType,
                "Document", null, IsNullable: true)],
            Outputs = [new OutputDefinition("output-1", "Report", new TypeReference("String"), storageDriverType,
                "Report", null, IsNullable: true)]
        };

        var executable = await CompileAsync(version);

        Assert.Single(executable.InputContract!.Inputs);
    }

    private Task<WorkflowExecutable> CompileAsync(WorkflowDefinitionVersion version) =>
        TestCompiler.Create(new FakeVersionStore(version), new FakeActivityVersionStore([_writeLineActivity]),
            _activityStructureService, TestWellKnownTypeRegistry.Create()).CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask();

    [Theory]
    [InlineData("Int32", "10", "0", false)]
    [InlineData("Boolean", "true", "false", false)]
    [InlineData("String", "\"hello\"", "\"\"", false)]
    [InlineData("String", "null", "\"override\"", true)]
    [InlineData("Object", "{\"a\":1}", "{\"b\":[2]}", false)]
    public async Task Persisted_literal_defaults_survive_compilation_reload_and_runtime_resolution(string alias, string defaultJson, string overrideJson, bool isNullable)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var declaration = new InputDefinition("input-1", "value", new TypeReference(alias), null, "Value", null,
            IsNullable: isNullable, IsRequired: false,
            DefaultValue: JsonSerializer.Deserialize<JsonElement>(defaultJson), DefaultSyntax: "Literal");
        var savedDeclaration = JsonSerializer.Deserialize<InputDefinition>(JsonSerializer.Serialize(declaration, options), options)!;
        var version = WorkflowVersion(Node("consumer", Text("first")));
        version.State = version.State! with { Inputs = [savedDeclaration] };
        var versions = new FakeActivityVersionStore([_writeLineActivity]);
        var registry = TestWellKnownTypeRegistry.Create();
        var compiler = TestCompiler.Create(new FakeVersionStore(version), versions, _activityStructureService, registry);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        var contract = JsonSerializer.Deserialize<WorkflowExecutableInputContract>(JsonSerializer.Serialize(executable.InputContract, options), options)!;
        var validator = new WorkflowExecutableInputValidator(registry);
        var omitted = validator.Validate(contract, []);
        var overridden = validator.Validate(contract,
            [new KeyValuePair<string, JsonElement>("value", JsonSerializer.Deserialize<JsonElement>(overrideJson))]);

        Assert.True(omitted.IsValid);
        Assert.Equal(defaultJson, omitted.NormalizedInputs["value"].GetRawText());
        Assert.True(overridden.IsValid);
        Assert.Equal(overrideJson, overridden.NormalizedInputs["value"].GetRawText());
    }

    private sealed class ObservingDataAuthority(IActivityDataSelectionAnalyzer inner) : IActivityDataSelectionAnalyzer
    {
        internal List<string> Revisions { get; } = [];
        internal bool ReplaceRevision { get; init; }
        public async ValueTask<ActivityDataSelectionAnalysis> AnalyzeAsync(ActivityDataSelectionDocument document,
            ActivityDataSelectionTarget? target = null, ActivityDataSelectionQuery? query = null,
            CancellationToken cancellationToken = default)
        {
            Revisions.Add(document.ContractRevision);
            var result = await inner.AnalyzeAsync(document, target, query, cancellationToken);
            return ReplaceRevision ? result with { ContractRevision = "another-candidate" } : result;
        }
    }

    [Fact]
    public void Compiler_preserves_the_current_main_pre_metadata_enricher_constructor()
    {
        var constructor = typeof(WorkflowExecutableCompiler).GetConstructor(
        [
            typeof(IWorkflowDefinitionVersionStore),
            typeof(IActivityDefinitionVersionStore),
            typeof(IActivityDefinitionVersionPublicationStore),
            typeof(IExecutableActivityTemplateReader),
            typeof(IWorkflowExecutableSourceReferenceReader),
            typeof(ActivityTemplatePlacer),
            typeof(RuntimeInputBindingCompiler),
            typeof(RuntimeOutputCaptureCompiler),
            typeof(WorkflowExecutableHasher),
            typeof(ActivityTreeProjector),
            typeof(ExecutableNodeCompiler),
            typeof(WorkflowExecutablePlacementSidecarContext)
        ]);

        Assert.NotNull(constructor);
    }

    /// <summary>
    /// Each row of the effective-policy table, compiled through publication. The binding and the pinned
    /// contract input take their policy from one function, so they agree; a secret reference adds its own minimum to the
    /// binding only. Columns: the input (<c>Label</c> undeclared, <c>Note</c> sensitive, <c>ApiKey</c> credential), the
    /// authored binding (null when unbound), the authored IsSensitive, then the contract's and the binding's
    /// IsSensitive and RequiresEncryption.
    /// </summary>
    public static TheoryData<string, string?, bool?, bool, bool, bool, bool> EffectivePolicyRows => new()
    {
        { nameof(DeclaredInputsActivity.Label), "Literal", null, false, false, false, false },
        { nameof(DeclaredInputsActivity.Label), "Literal", false, false, false, false, false },
        { nameof(DeclaredInputsActivity.Label), "Literal", true, true, false, true, false },
        { nameof(DeclaredInputsActivity.Label), "Secret", null, false, false, true, true },
        { nameof(DeclaredInputsActivity.Note), "Literal", null, true, false, true, false },
        { nameof(DeclaredInputsActivity.Note), "Literal", true, true, false, true, false },
        { nameof(DeclaredInputsActivity.Note), "Secret", null, true, false, true, true },
        { nameof(DeclaredInputsActivity.ApiKey), null, null, true, true, true, true },
        { nameof(DeclaredInputsActivity.ApiKey), "Secret", null, true, true, true, true },
        { nameof(DeclaredInputsActivity.ApiKey), "Secret", true, true, true, true, true }
    };

    [Theory]
    [MemberData(nameof(EffectivePolicyRows))]
    public async Task Both_compile_paths_apply_the_declaration_and_agree(
        string inputKey,
        string? binding,
        bool? authoredIsSensitive,
        bool contractIsSensitive,
        bool contractRequiresEncryption,
        bool bindingIsSensitive,
        bool bindingRequiresEncryption)
    {
        var node = await CompileDeclaredInputAsync(inputKey, binding, authoredIsSensitive);

        var contractPolicy = node.ActivityContract!.Inputs[inputKey].Policy;
        var bindingPolicy = node.InputBindings[inputKey].EffectivePolicy;
        Assert.Equal((contractIsSensitive, contractRequiresEncryption), (contractPolicy.IsSensitive, contractPolicy.RequiresEncryption));
        Assert.Equal((bindingIsSensitive, bindingRequiresEncryption), (bindingPolicy.IsSensitive, bindingPolicy.RequiresEncryption));
        Assert.True(bindingPolicy.Satisfies(ValuePolicyCombiner.ToProtectionPolicy(contractPolicy)));
    }

    [Theory]
    [InlineData(nameof(DeclaredInputsActivity.Note), "Literal")]
    [InlineData(nameof(DeclaredInputsActivity.ApiKey), "Secret")]
    public async Task Publication_refuses_a_binding_that_marks_a_declared_sensitive_input_not_sensitive(string inputKey, string binding)
    {
        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            CompileDeclaredInputAsync(inputKey, binding, authoredIsSensitive: false));

        Assert.Equal(
            $"VF-ACT-005: Input '{inputKey}' on activity node '{SecretBindingCompilerFixture.NodeId}' is declared sensitive, so its binding cannot mark it not sensitive.",
            exception.Message);
    }

    [Fact]
    public async Task The_pinned_contract_carries_the_credential_flag_only_where_declared()
    {
        var node = await CompileDeclaredInputAsync(nameof(DeclaredInputsActivity.Label), "Literal", null);

        Assert.Equal(
            [nameof(DeclaredInputsActivity.ApiKey)],
            node.ActivityContract!.Inputs.Values.Where(input => input.IsCredential).Select(input => input.Key));
    }

    [Fact]
    public void Secret_admission_uses_the_class_for_the_pinned_activity_major()
    {
        const string key = "Fixture.PinnedSecret";
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(typeof(RefusingSecretVersion), key);
        var structures = ActivityStructureService();
        var compiler = new ExecutableNodeCompiler(structures, registry, new RuntimeInputBindingCompiler(registry), LeafOutputCompiler(),
            installedActivities: [new(typeof(AllowingSecretVersion)), new(typeof(RefusingSecretVersion))]);
        var projector = new ActivityTreeProjector(structures);

        var accepted = Compile("1.0.0");
        Assert.Equal(RuntimeInputBindingSource.SecretRead, accepted.InputBindings["Token"].Source);
        Assert.Equal(key, accepted.ActivityContract!.Activation.Capability);
        var refused = Assert.ThrowsAny<ArgumentException>(() => Compile("2.0.0"));
        Assert.Contains("VF-ACT-012", refused.Message, StringComparison.Ordinal);

        ExecutableNode Compile(string version)
        {
            var catalogVersion = new ActivityDefinitionVersion(version, "secret-definition")
            {
                Id = "secret-version",
                Definition = new ActivityDefinition { Id = "secret-definition", ActivityTypeKey = key },
                ProviderKey = WellKnownRuntimeActivityConsumers.ClrActivity,
                ProviderSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
                ConsumerKey = WellKnownRuntimeActivityConsumers.ClrActivity,
                ConsumerSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
                DescriptorPayload = JsonSerializer.SerializeToElement(new { typeAlias = key }),
                Inputs = [new("Token", "Token", new("String"), null, "Token", null, IsNullable: true)]
            };
            var node = new ActivityNode("secret", catalogVersion.Id, [SecretBindingCompilerFixture.Secret("Token")], []);
            return compiler.CompileRoot(node, projector.Project(node), new Dictionary<string, ActivityDefinitionVersion> { [catalogVersion.Id] = catalogVersion });
        }
    }

    [Activity("Fixture.PinnedSecret")]
    [Version("1.0.0")]
    private class AllowingSecretVersion : Activity<ActivityUnit>
    {
        [ActivityInput]
        public string? Token { get; set; }

        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) =>
            throw new InvalidOperationException("Publication cannot execute an activity.");
    }

    [Activity("Fixture.PinnedSecret")]
    [Version("2.0.0")]
    [RefusesSecretBinding("Token", SecretBindingRefusalReason.FixedAtPublish)]
    private sealed class RefusingSecretVersion : AllowingSecretVersion;

    [Fact]
    public void A_source_owned_template_root_pins_the_declaration_and_its_occurrences_refuse_a_literal_on_the_credential()
    {
        // The pinned-contract path (ActivityTemplatePlacer) has no catalog input: it reads the template root's contract.
        var types = TestWellKnownTypeRegistry.Create();
        types.RegisterType(typeof(DeclaredInputsActivity), TypeAliasConvention.CanonicalAlias(typeof(DeclaredInputsActivity)));
        var compiler = new RuntimeInputBindingCompiler(types);
        var root = new ExecutableNodeCompiler(ActivityStructureService(), types, compiler, LeafOutputCompiler())
            .CompileSourceOwnedRoot(SecretBindingCompilerFixture.ClrActivityVersion(typeof(DeclaredInputsActivity)));

        var inputs = root.ActivityContract!.Inputs;
        Assert.True(inputs[nameof(DeclaredInputsActivity.ApiKey)].IsCredential);
        Assert.Equal((true, true), (inputs[nameof(DeclaredInputsActivity.ApiKey)].Policy.IsSensitive, inputs[nameof(DeclaredInputsActivity.ApiKey)].Policy.RequiresEncryption));
        Assert.False(inputs[nameof(DeclaredInputsActivity.Note)].IsCredential);
        Assert.Equal((true, false), (inputs[nameof(DeclaredInputsActivity.Note)].Policy.IsSensitive, inputs[nameof(DeclaredInputsActivity.Note)].Policy.RequiresEncryption));

        var exception = Assert.Throws<CredentialLiteralRefusedException>(() =>
            compiler.CompileAll("occurrence-1", inputs.Values, [new WorkflowArgumentState(nameof(DeclaredInputsActivity.ApiKey), ArgumentValue.FromClr("typed-in", "Literal"), null, null, null, null)]));
        Assert.Equal(
            CredentialLiteralFinding.For("occurrence-1", nameof(DeclaredInputsActivity.ApiKey), nameof(DeclaredInputsActivity.ApiKey)),
            Assert.Single(exception.Findings));
    }

    /// <summary>A literal, a value read and an expression, each a binding the credential-literal rule refuses.</summary>
    public static TheoryData<ArgumentValue> RefusedCredentialBindings => new()
    {
        ArgumentValue.FromClr(JsonSerializer.SerializeToElement("typed-in"), "Literal"),
        ArgumentValue.FromClr(JsonSerializer.SerializeToElement("variable-reference"), "Variable"),
        ArgumentValue.FromClr(JsonSerializer.SerializeToElement("'typed-in'"), "JavaScript")
    };

    [Theory]
    [MemberData(nameof(RefusedCredentialBindings))]
    public async Task A_literal_or_expression_on_a_credential_input_is_refused_by_the_credential_literal_rule_ahead_of_VF_ACT_011(ArgumentValue value)
    {
        // The credential rule judges the binding before VF-ACT-011 is reached.
        var exception = await SecretBindingCompilerFixture.AssertRefusedAsync(
            SecretBindingCompilerFixture.Node(typeof(DeclaredInputsActivity), new WorkflowArgumentState(nameof(DeclaredInputsActivity.ApiKey), value, null, null, null, null)),
            [typeof(DeclaredInputsActivity)]);

        var refusal = Assert.IsType<CredentialLiteralRefusedException>(exception.InnerException);
        Assert.Equal(
            CredentialLiteralFinding.For(SecretBindingCompilerFixture.NodeId, nameof(DeclaredInputsActivity.ApiKey), nameof(DeclaredInputsActivity.ApiKey)),
            Assert.Single(refusal.Findings));
        Assert.StartsWith("Inputs/CredentialLiteral", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretBindingDiagnostics.EncryptionRequiredBindingCode, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_secret_reference_on_a_credential_input_is_compiled()
    {
        var executable = await SecretBindingCompilerFixture.CompileAsync(
            SecretBindingCompilerFixture.Node(typeof(DeclaredInputsActivity), SecretBindingCompilerFixture.Secret(nameof(DeclaredInputsActivity.ApiKey))),
            [typeof(DeclaredInputsActivity)]);

        Assert.Equal(RuntimeInputBindingSource.SecretRead, executable.RootActivity.InputBindings[nameof(DeclaredInputsActivity.ApiKey)].Source);
    }

    [Fact]
    public void The_pinned_contract_path_reads_the_credential_flag_and_never_infers_it_from_encryption()
    {
        // A pinned input whose policy asks for encryption without the input being a credential stays not sensitive, so
        // an authored IsSensitive false is no downgrade. The same policy flagged a credential is sensitive.
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var policy = new ActivityValuePolicy(IsPersistable: true, IsSensitive: false, RequiresEncryption: true);
        var secret = SecretBindingCompilerFixture.Secret("token") with { IsSensitive = false };

        var notCredential = Assert.Single(compiler.CompileAll("node-1", [PinnedInput(policy, isCredential: false)], [secret])).Value;
        var unbound = Assert.Single(compiler.CompileAll("node-1", [PinnedInput(policy, isCredential: false)], [])).Value;
        var unboundCredential = Assert.Single(compiler.CompileAll("node-1", [PinnedInput(policy, isCredential: true)], [])).Value;
        var downgrade = Assert.Throws<InvalidOperationException>(() => compiler.CompileAll("node-1", [PinnedInput(policy, isCredential: true)], [secret]));

        Assert.Equal(RuntimeInputBindingSource.SecretRead, notCredential.Source);
        Assert.Equal((false, true), (unbound.EffectivePolicy.IsSensitive, unbound.EffectivePolicy.RequiresEncryption));
        Assert.Equal((true, true), (unboundCredential.EffectivePolicy.IsSensitive, unboundCredential.EffectivePolicy.RequiresEncryption));
        Assert.StartsWith("VF-ACT-005: Input 'token' on activity node 'node-1' is declared sensitive", downgrade.Message, StringComparison.Ordinal);

        static Elsa.Activities.Runtime.Core.Models.ActivityInputContract PinnedInput(ActivityValuePolicy policy, bool isCredential) =>
            new("token", "Token", new ValueTypeDescriptor("String"), false, true, false, null, policy, isCredential: isCredential);
    }

    [Fact]
    public async Task An_undeclared_input_keeps_its_contract_fingerprint_and_refuses_pre_migration_hashes()
    {
        // Q11 regenerates pre-stable identities once. The first stable release freezes these pins;
        // the current consumer must never accept the superseded verifier's hashes.
        var unbound = await SecretBindingCompilerFixture.CompileAsync(SecretBindingCompilerFixture.Node(typeof(TestWriteLineActivity)), [typeof(TestWriteLineActivity)]);
        var literal = await SecretBindingCompilerFixture.CompileAsync(
            SecretBindingCompilerFixture.Node(typeof(TestWriteLineActivity), new WorkflowArgumentState("Text", ArgumentValue.FromClr(JsonSerializer.SerializeToElement("hello"), "Literal"), null, null, null, null)),
            [typeof(TestWriteLineActivity)]);

        Pin("sha256:eadb27272b5b400e8ba3560cc70e7ae9e545d0ea592efd1df5ec6e61a1051811", unbound.RootActivity.ActivityContract!.SchemaFingerprint);
        Assert.Equal(unbound.RootActivity.ActivityContract.SchemaFingerprint, literal.RootActivity.ActivityContract!.SchemaFingerprint);
        Pin("sha256:20dfb2b786da9b7a33db97bc46290644a1fc0e4a4091a4d0872d0ad2305bb6dd", unbound.Identity.ArtifactHash);
        Pin("sha256:c85b8e878532897f76801ceaf0e28f6c52556ae1c6b8b4c21df866e042fcae70", literal.Identity.ArtifactHash);
        AssertLegacyHash(unbound, "sha256:0e1f299d066b2d136264598e6b1725ba9a28e974807cd7db0df8a7330b4a67ff");
        AssertLegacyHash(literal, "sha256:7b4d6b3a6d8b5c00b228dcb91f73de2f775839f9adc14beddd0b3639d96adf0d");

        static void AssertLegacyHash(WorkflowExecutable executable, string hash)
        {
            var hasher = new Elsa.Workflows.Runtime.Services.Executables.WorkflowExecutableHasher();
            var identity = executable.Identity;
            var historicalIdentity = new WorkflowExecutableIdentity(hasher.CreateArtifactId("artifact-", hash), identity.DefinitionId,
                identity.DefinitionVersionId, identity.ArtifactVersion, hash);
            Assert.False(hasher.MatchesHash(LegacyWorkflowHashFixture.WithRoot(executable, executable.RootActivity,
                declaredIdentity: historicalIdentity)));
        }

        void Pin(string expected, string actual) => Assert.True(expected == actual,
            $"First-stable hash pin: expected {expected}; actual {actual}; contract {unbound.RootActivity.ActivityContract!.SchemaFingerprint}; unbound {unbound.Identity.ArtifactHash}; literal {literal.Identity.ArtifactHash}");
    }

    [Fact]
    public void A_credential_declaration_moves_the_contract_fingerprint()
    {
        Assert.NotEqual(SingleInputContract(isCredential: false).SchemaFingerprint, SingleInputContract(isCredential: true).SchemaFingerprint);

        static Elsa.Activities.Runtime.Core.Models.ActivityContract SingleInputContract(bool isCredential) =>
            new(
                "test.activity",
                "1.0.0",
                "test",
                JsonSerializer.SerializeToElement(new { type = "test" }),
                [new Elsa.Activities.Runtime.Core.Models.ActivityInputContract("token", "Token", new ValueTypeDescriptor("String"), false, true, false, null, ActivityValuePolicy.Default, isCredential: isCredential)],
                new ActivityResultContract(new ValueTypeDescriptor("Elsa.Unit"), true, ActivityValuePolicy.Default, []),
                [ActivityOutcomes.Done],
                new ActivityActivationRequirement("test", "test.activity"));
    }

    [Fact]
    public void Background_execution_capability_is_opt_in_fingerprinted_and_omitted_when_false()
    {
        var inlineContract = BackgroundContract(supportsBackgroundExecution: false);
        var backgroundContract = BackgroundContract(supportsBackgroundExecution: true);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var inlineJson = JsonSerializer.Serialize(inlineContract, options);
        var backgroundJson = JsonSerializer.Serialize(backgroundContract, options);
        var restored = JsonSerializer.Deserialize<Elsa.Activities.Runtime.Core.Models.ActivityContract>(backgroundJson, options)!;

        Assert.False(inlineContract.SupportsBackgroundExecution);
        Assert.DoesNotContain("supportsBackgroundExecution", inlineJson, StringComparison.Ordinal);
        Assert.True(backgroundContract.SupportsBackgroundExecution);
        Assert.Contains("supportsBackgroundExecution", backgroundJson, StringComparison.Ordinal);
        Assert.NotEqual(inlineContract.SchemaFingerprint, backgroundContract.SchemaFingerprint);
        Assert.Equal(backgroundContract.SchemaFingerprint, restored.SchemaFingerprint);
        Assert.True(restored.SupportsBackgroundExecution);

        static Elsa.Activities.Runtime.Core.Models.ActivityContract BackgroundContract(bool supportsBackgroundExecution) => new(
            "test.activity",
            "1.0.0",
            "test",
            JsonSerializer.SerializeToElement(new { type = "test" }),
            [],
            new ActivityResultContract(
                new ValueTypeDescriptor("Elsa.Unit"),
                isRequired: true,
                ActivityValuePolicy.Default with { Lifecycle = ActivityValueLifecycle.Result },
                []),
            [ActivityOutcomes.Done],
            new ActivityActivationRequirement("test", "test.activity"),
            Elsa.Activities.Runtime.Core.Models.SideEffectProfile.External,
            supportsBackgroundExecution: supportsBackgroundExecution);
    }

    [Fact]
    public async Task Background_safe_unit_activity_compiles_and_only_nondefault_placement_changes_artifact_hashes()
    {
        var inline = await CompileBackgroundActivityAsync(
            typeof(BackgroundSafeUnitActivity),
            "activity-background-safe-unit",
            ActivityExecutionPlacement.Inline);
        var background = await CompileBackgroundActivityAsync(
            typeof(BackgroundSafeUnitActivity),
            "activity-background-safe-unit",
            ActivityExecutionPlacement.Background);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var inlineAuthoredJson = JsonSerializer.Serialize(Node("authored", Text("hello")), options);
        var backgroundAuthoredJson = JsonSerializer.Serialize(
            Node("authored", Text("hello")) with { ExecutionPlacement = ActivityExecutionPlacement.Background },
            options);
        var inlineNodeJson = JsonSerializer.Serialize(inline.RootActivity, options);
        var backgroundNodeJson = JsonSerializer.Serialize(background.RootActivity, options);
        using var backgroundAuthoredDocument = JsonDocument.Parse(backgroundAuthoredJson);
        using var backgroundJson = JsonDocument.Parse(backgroundNodeJson);
        var restoredNode = JsonSerializer.Deserialize<ExecutableNode>(backgroundNodeJson, options)!;
        var hasher = new WorkflowExecutableHasher();

        Assert.Equal(ActivityExecutionPlacement.Inline, inline.RootActivity.ExecutionPlacement);
        Assert.Equal(ActivityExecutionPlacement.Background, background.RootActivity.ExecutionPlacement);
        Assert.True(background.RootActivity.ActivityContract!.SupportsBackgroundExecution);
        Assert.DoesNotContain("executionPlacement", inlineAuthoredJson, StringComparison.Ordinal);
        Assert.Equal((int)ActivityExecutionPlacement.Background, backgroundAuthoredDocument.RootElement.GetProperty("executionPlacement").GetInt32());
        Assert.DoesNotContain("executionPlacement", inlineNodeJson, StringComparison.Ordinal);
        Assert.Equal((int)ActivityExecutionPlacement.Background, backgroundJson.RootElement.GetProperty("executionPlacement").GetInt32());
        Assert.Equal(ActivityExecutionPlacement.Background, restoredNode.ExecutionPlacement);
        Assert.NotEqual(hasher.ComputeHash(inline.RootActivity), hasher.ComputeHash(background.RootActivity));
        Assert.NotEqual(
            hasher.ComputeHash(inline.RootActivity, inline.InputContract!, inline.Dependencies),
            hasher.ComputeHash(background.RootActivity, background.InputContract!, background.Dependencies));
        Assert.NotEqual(inline.Identity.ArtifactHash, background.Identity.ArtifactHash);

        var scalar = await CompileBackgroundActivityAsync(
            typeof(BackgroundSafeScalarActivity),
            "activity-background-safe-scalar",
            ActivityExecutionPlacement.Background);
        var dto = await CompileBackgroundActivityAsync(
            typeof(BackgroundSafeDtoActivity),
            "activity-background-safe-dto",
            ActivityExecutionPlacement.Background);
        Assert.Equal("Int32", scalar.RootActivity.ActivityContract!.Result.Type.Alias);
        Assert.Equal(TypeAliasConvention.CanonicalAlias(typeof(BackgroundSafeResult)), dto.RootActivity.ActivityContract!.Result.Type.Alias);
    }

    [Fact]
    public async Task Background_placement_survives_real_metadata_enrichment_during_publication()
    {
        var executable = await BackgroundCompiler(
                typeof(BackgroundSafeUnitActivity),
                "activity-background-safe-unit",
                ActivityExecutionPlacement.Background,
                metadataEnricher: MetadataEnricher(new FixedMetadataSource("background-node", "runtime.pin", "pinned-value")))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal(ActivityExecutionPlacement.Background, executable.RootActivity.ExecutionPlacement);
        Assert.Equal("pinned-value", executable.RootActivity.Metadata["runtime.pin"]);
        Assert.True(executable.RootActivity.ActivityContract!.SupportsBackgroundExecution);
    }

    [Fact]
    public async Task Background_placement_refuses_an_outcome_only_consumer_even_when_marked_safe()
    {
        var inline = await CompileBackgroundActivityAsync(typeof(BackgroundSafeOutcomeConsumer), "outcome-consumer", ActivityExecutionPlacement.Inline);
        Assert.Equal(ActivityExecutionPlacement.Inline, inline.RootActivity.ExecutionPlacement);

        var refusal = await AssertBackgroundRefusedAsync(BackgroundCompiler(
            typeof(BackgroundSafeOutcomeConsumer), "outcome-consumer", ActivityExecutionPlacement.Background));
        Assert.Contains("VF-BG-001 (C1):", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("structural activities and nodes with children", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Background_placement_refuses_unmarked_structural_intrinsic_object_and_sensitive_result_nodes()
    {
        var unmarked = await AssertBackgroundRefusedAsync(
            Compiler(WorkflowVersion(Node("write-one", Text("hello")) with { ExecutionPlacement = ActivityExecutionPlacement.Background })));
        Assert.Contains("does not declare BackgroundExecutionSafe", unmarked.Message, StringComparison.Ordinal);

        var structuralCompiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(SequenceNode("sequence", []) with { ExecutionPlacement = ActivityExecutionPlacement.Background })),
            new FakeActivityVersionStore([_sequenceActivity]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create());
        var structural = await AssertBackgroundRefusedAsync(structuralCompiler);
        Assert.Contains("VF-BG-001 (C1):", structural.Message, StringComparison.Ordinal);
        Assert.Contains("structural activities and nodes with children", structural.Message, StringComparison.Ordinal);

        var intrinsicCompiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(new ActivityNode("intrinsic", "", [], [])
            {
                Intrinsic = new AuthoredWorkflowIntrinsic(
                    AuthoredWorkflowIntrinsicKind.Return,
                    new TypeReference("String")),
                ExecutionPlacement = ActivityExecutionPlacement.Background
            })),
            new FakeActivityVersionStore([]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create());
        var intrinsic = await AssertBackgroundRefusedAsync(intrinsicCompiler);
        Assert.Contains("VF-BG-001 (C1): Background execution is not eligible for activity node 'intrinsic': engine intrinsics cannot run as background activities", intrinsic.Message, StringComparison.Ordinal);

        var untyped = await AssertBackgroundRefusedAsync(BackgroundCompiler(
            typeof(BackgroundSafeObjectActivity),
            "activity-background-object",
            ActivityExecutionPlacement.Background));
        Assert.Contains("VF-BG-001 (C3):", untyped.Message, StringComparison.Ordinal);
        Assert.Contains("untyped object results are not supported", untyped.Message, StringComparison.Ordinal);

        var transient = await AssertBackgroundRefusedAsync(BackgroundCompiler(
            typeof(BackgroundSafeStreamActivity),
            "activity-background-stream",
            ActivityExecutionPlacement.Background));
        Assert.Contains("VF-BG-001 (C4):", transient.Message, StringComparison.Ordinal);
        Assert.Contains("transient result values are not supported", transient.Message, StringComparison.Ordinal);

        var sensitive = await AssertBackgroundRefusedAsync(BackgroundCompiler(
            typeof(BackgroundSafeResultActivity),
            "activity-background-sensitive-result",
            ActivityExecutionPlacement.Background,
            authoredOutputs:
            [
                new ArgumentState(
                    "value",
                    ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new { referenceKey = "result-value" }), "Variable"),
                    null,
                    null,
                    null,
                    IsSensitive: true)
            ],
            variables: [new("result-value", "Result Value", new TypeReference("String"), null, null)]));
        Assert.Contains("VF-BG-001 (C5):", sensitive.Message, StringComparison.Ordinal);
        Assert.Contains("sensitive or encryption-required result values are not supported", sensitive.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Background_placement_rejects_unknown_enum_values_before_compilation()
    {
        var compiler = Compiler(WorkflowVersion(Node("write-one", Text("hello")) with
        {
            ExecutionPlacement = (ActivityExecutionPlacement)999
        }));

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("VF-BG-001", exception.Message, StringComparison.Ordinal);
        Assert.Contains("is not defined", exception.Message, StringComparison.Ordinal);
    }

    private async Task<WorkflowExecutable> CompileBackgroundActivityAsync(
        Type activityType,
        string activityVersionId,
        ActivityExecutionPlacement placement) =>
        await BackgroundCompiler(activityType, activityVersionId, placement)
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));

    private WorkflowExecutableCompiler BackgroundCompiler(
        Type activityType,
        string activityVersionId,
        ActivityExecutionPlacement placement,
        IReadOnlyCollection<ArgumentState>? authoredOutputs = null,
        IReadOnlyCollection<Elsa.Expressions.Core.Models.VariableDefinition>? variables = null,
        IExecutableNodeMetadataEnricher? metadataEnricher = null)
    {
        var typeAlias = TypeAliasConvention.CanonicalAlias(activityType);
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(activityType, typeAlias);
        var activityVersion = ClrActivityVersion(activityVersionId, $"test.{activityType.Name}", typeAlias);
        if (activityType == typeof(BackgroundSafeResultActivity))
        {
            activityVersion.Outputs =
            [
                new OutputDefinition(
                    "value",
                    "Value",
                    new TypeReference("String"),
                    null,
                    "Value",
                    null,
                    IsNullable: false,
                    IsRequired: true)
            ];
        }

        return TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(
                new ActivityNode("background-node", activityVersionId, [], authoredOutputs ?? [])
                {
                    ExecutionPlacement = placement
                },
                variables: variables)),
            new FakeActivityVersionStore([activityVersion]),
            _activityStructureService,
            registry,
            metadataEnricher: metadataEnricher);
    }

    private static async Task<WorkflowExecutableCompilationException> AssertBackgroundRefusedAsync(
        WorkflowExecutableCompiler compiler) =>
        await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

    private static async Task<ExecutableNode> CompileDeclaredInputAsync(string inputKey, string? binding, bool? authoredIsSensitive)
    {
        WorkflowArgumentState[] inputs = binding switch
        {
            null => [],
            "Secret" => [SecretBindingCompilerFixture.Secret(inputKey) with { IsSensitive = authoredIsSensitive }],
            _ => [new WorkflowArgumentState(inputKey, ArgumentValue.FromClr("authored", binding), null, null, null, authoredIsSensitive)]
        };
        var executable = await SecretBindingCompilerFixture.CompileAsync(
            SecretBindingCompilerFixture.Node(typeof(DeclaredInputsActivity), inputs),
            [typeof(DeclaredInputsActivity)]);
        return executable.RootActivity;
    }

    private readonly ActivityDefinitionVersion _writeLineActivity = ActivityVersion("activity-write-line", "Text", new TypeReference("String"));
    private readonly ActivityDefinitionVersion _writeLinesActivity = ActivityVersion("activity-write-lines", "Lines", new TypeReference("String", CollectionKind.List));
    private readonly ActivityDefinitionVersion _sequenceActivity = ActivityVersion("activity-sequence", typeof(SequenceActivity).FullName!);
    private readonly ActivityDefinitionVersion _flowchartActivity = ActivityVersion("activity-flowchart", typeof(FlowchartActivity).FullName!);
    private readonly ActivityDefinitionVersion _legacyTriggerActivity = LegacyTriggerActivityVersion();
    private readonly IActivityStructureService _activityStructureService = ActivityStructureService();

    [Fact]
    public async Task CompilesPublishedWorkflowExecutableWithPublishedScope()
    {
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var compiler = Compiler(WorkflowVersion(Node("write-one", Text("hello"))));

        var executable = await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: now,
            PublishedAt: now,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-"));

        Assert.StartsWith("artifact-", executable.Identity.ArtifactId, StringComparison.Ordinal);
        Assert.Equal("write-one", executable.RootActivity.ExecutableNodeId);
        Assert.Equal(
            new RuntimeRequirement(WellKnownRuntimeActivityConsumers.ClrActivity, RuntimeActivityDescriptor.InitialSchemaVersion),
            Assert.Single(executable.RuntimeRequirements));
    }

    [Fact]
    public async Task Compiles_the_chosen_persistence_mode_onto_the_executable_and_into_the_behavioral_hash()
    {
        // The chosen mode flows design → publish → executable and is behavioral content: a mode change is a distinct
        // artifact identity, never a silent alias of the same graph.
        var now = new DateTimeOffset(2026, 7, 20, 12, 0, 0, TimeSpan.Zero);
        var node = Node("write-one", Text("hello"));
        var unchosen = await Compiler(WorkflowVersion(node)).CompileAsync(NewRequest(now));
        var balanced = await Compiler(WorkflowVersionWithPersistenceMode(node, "Balanced")).CompileAsync(NewRequest(now));
        var durable = await Compiler(WorkflowVersionWithPersistenceMode(node, "Durable")).CompileAsync(NewRequest(now));
        var ephemeral = await Compiler(WorkflowVersionWithPersistenceMode(node, "Ephemeral")).CompileAsync(NewRequest(now));

        Assert.Null(unchosen.PersistenceMode);
        Assert.Equal(PersistenceMode.Balanced, balanced.PersistenceMode);
        Assert.Equal(PersistenceMode.Durable, durable.PersistenceMode);
        Assert.Equal(PersistenceMode.Ephemeral, ephemeral.PersistenceMode);

        // Distinct behavior ⇒ distinct content hash; no choice stays byte-identical to the payload without the field.
        var hashes = new[] { unchosen, balanced, durable, ephemeral }.Select(executable => executable.Identity.ArtifactHash).ToArray();
        Assert.Equal(hashes.Length, hashes.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Resolves_and_pins_the_authored_or_effective_default_incident_strategy_into_behavioral_identity()
    {
        var now = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero);
        var catalog = new TestIncidentStrategyCatalog(
            [
                IncidentStrategyBuiltIns.Fault,
                IncidentStrategyBuiltIns.ContinueWithIncidents
            ],
            IncidentStrategyBuiltIns.FaultReference);
        var root = Node("write-one", Text("hello"));
        var inherited = await Compiler(WorkflowVersion(root), catalog).CompileAsync(NewRequest(now));
        var continued = await Compiler(
                WorkflowVersion(root, incidentStrategy: new IncidentStrategyReference("continuewithincidents", "1")),
                catalog)
            .CompileAsync(NewRequest(now));

        Assert.Equal(IncidentStrategyBuiltIns.FaultReference, inherited.IncidentStrategy);
        Assert.Equal(IncidentStrategyBuiltIns.ContinueWithIncidentsReference, continued.IncidentStrategy);
        Assert.Equal("ContinueWithIncidents", continued.IncidentStrategy.Alias);
        Assert.NotEqual(inherited.Identity.ArtifactHash, continued.Identity.ArtifactHash);
    }

    [Fact]
    public async Task Rejects_an_unknown_authored_incident_strategy_during_compilation()
    {
        var catalog = new TestIncidentStrategyCatalog(
            [IncidentStrategyBuiltIns.Fault],
            IncidentStrategyBuiltIns.FaultReference);
        var compiler = Compiler(
            WorkflowVersion(Node("write-one", Text("hello")), incidentStrategy: new IncidentStrategyReference("example.custom", "42")),
            catalog);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("example.custom/42", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task No_chosen_persistence_mode_compiles_to_the_host_default(string? persistenceMode)
    {
        var now = new DateTimeOffset(2026, 7, 20, 12, 0, 0, TimeSpan.Zero);
        var node = Node("write-one", Text("hello"));
        var unchosen = await Compiler(WorkflowVersion(node)).CompileAsync(NewRequest(now));
        var blank = await Compiler(WorkflowVersionWithPersistenceMode(node, persistenceMode)).CompileAsync(NewRequest(now));

        Assert.Null(blank.PersistenceMode);
        Assert.Equal(unchosen.Identity.ArtifactHash, blank.Identity.ArtifactHash);
    }

    [Theory]
    [InlineData("EveryOtherTuesday")]
    [InlineData("balanced")]
    [InlineData("ephemeral")]
    [InlineData("1")]
    [InlineData("Immediate")]
    [InlineData("Coalesced")]
    public async Task Unrecognized_persistence_mode_fails_publication(string persistenceMode)
    {
        var compiler = Compiler(WorkflowVersionWithPersistenceMode(Node("write-one", Text("hello")), persistenceMode));

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains($"'{persistenceMode}'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolves_exact_reusable_version_places_template_and_compiles_expression_default()
    {
        var contract = new DesignActivityContract("1", [new DesignActivityInputContract(
            "value", "Value", new TypeReference("Int32"), false,
            false, new("JavaScript", JsonSerializer.SerializeToElement("40 + 2")), "elsa.json")], [new ActivityOutputContract(
            "result", "Result", new TypeReference("Int32"), true, false, "elsa.json")], []);
        var root = new ExecutableNode(
            "local-root", "local-root", "test.boundary", "1",
            new("test.boundary", "1", JsonSerializer.SerializeToElement(new { plan = 1 })),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(),
            [new ExecutableChildSlot("Graph.Entry", [new ExecutableNode(
                "local-child", "local-child", "test.child", "1",
                new("test.child", "1", JsonSerializer.SerializeToElement(new { plan = 2 })),
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>())])],
            activityContract: BoundaryRuntimeContract(hasValueInput: true, outputProjectionKey: "result"));
        var template = new ExecutableActivityTemplate(
            "template-reusable", "hash-reusable", root, new Dictionary<string, WorkflowExecutableResumeTarget>(),
            [], [], [], "fingerprint", new Dictionary<string, string>(), DateTimeOffset.UnixEpoch);
        var publication = new ActivityDefinitionVersionPublication
        {
            Id = "version-reusable",
            DefinitionVersionId = "version-reusable",
            DefinitionId = "definition-reusable",
            Version = "3.2.1",
            ActivityTypeKey = "activity.reusable",
            ResolutionKind = ActivityDefinitionVersionResolutionKind.ReusableTemplateBoundary,
            Contract = contract,
            Provider = new("test", "1", JsonSerializer.SerializeToElement(new { })),
            TemplateId = template.TemplateId,
            TemplateHash = template.TemplateHash,
            SourceReferenceId = "source-reusable",
            ProviderFingerprint = "fingerprint",
            DirectDependencyCount = 0,
            ClosedTemplateCount = 0,
            RuntimeRequirements = [],
            Lifecycle = ActivityDefinitionVersionLifecycle.Active
        };
        var sourceReference = new WorkflowExecutableSourceReference(
            "source-reusable", template.TemplateId, "ActivityDefinitionVersion", publication.DefinitionVersionId,
            publication.Version, publication.DefinitionId, publication.DefinitionVersionId, publication.Version,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, WorkflowExecutableReferenceScope.Published,
            LayoutSidecar: new ExecutableLayoutSidecar([new(
                "layout", ActivityInvocationOrigin.Empty, template.TemplateHash,
                [new("local-root", "local-root", "local-root", 1, 2)], [])]));
        var sidecars = new WorkflowExecutablePlacementSidecarContext();
        var outputTarget = new WorkflowArgumentState(
            "result",
            ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new { referenceKey = "caller-result", declaringScopeId = "workflow" }), "Variable"),
            null, null, null, null);
        var compiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(
                new ActivityNode("use-reusable", publication.DefinitionVersionId, [], [outputTarget]),
                variables: [new("caller-result", "CallerResult", new TypeReference("Int32"), null, null)])),
            new FakeActivityVersionStore([]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create(),
            new SinglePublicationStore(publication),
            new ReusableTemplateReader(template),
            new ReusableSourceReader(sourceReference),
            sidecars);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal("activity.reusable", executable.RootActivity.ActivityType);
        Assert.Matches("^node-[0-9a-f]{64}$", executable.RootActivity.ExecutableNodeId);
        var binding = executable.RootActivity.InputBindings["value"];
        Assert.Equal(RuntimeInputBindingSource.Expression, binding.Source);
        Assert.Equal("JavaScript", binding.Expression!.Language);
        Assert.Equal("40 + 2", binding.Expression.Expression);
        var capture = executable.RootActivity.OutputCaptures["result"];
        Assert.Equal("variable:CallerResult", capture.ValueId);
        Assert.Equal("CallerResult", capture.Metadata[RuntimeMetadataKeys.VariableName]);
        Assert.True(capture.CaptureOnSuccessfulCompletion);
        Assert.Equal("version-reusable", executable.RootActivity.Descriptor.Payload.GetProperty("definitionVersionId").GetString());
        Assert.Single(sidecars.Get("version-1").BoundarySegments);

    }

    [Fact]
    public async Task Placed_reusable_activity_binds_an_authored_literal_to_a_contract_input()
    {
        // #930 (part 2): a value authored on a placed design-owned reusable activity for one of its public
        // contract inputs must lower to a literal boundary binding that reaches the published executable.
        var compiler = PlacedReusableCompiler(new WorkflowArgumentState(
            "value",
            ArgumentValue.FromClr(JsonSerializer.SerializeToElement(42), "Literal"),
            null, null, null, null));

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var binding = executable.RootActivity.InputBindings["value"];
        Assert.Equal(RuntimeInputBindingSource.Literal, binding.Source);
        Assert.Equal(42, binding.LiteralValue!.Value.GetInt32());
    }

    [Fact]
    public async Task Placed_reusable_activity_accepts_an_omitted_optional_String_input_by_its_type()
    {
        var executable = await PlacedReusableCompiler(authoredInput: null, valueTypeAlias: "String", primaryInputIsRequired: false)
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        Assert.Equal(ValuePresence.Absent, executable.RootActivity.InputBindings["value"].Literal!.Presence);
    }

    [Fact]
    public async Task Placed_reusable_activity_accepts_an_authored_value_for_an_optional_nonnullable_reference_input()
    {
        var compiler = PlacedReusableCompiler(
            new WorkflowArgumentState("value", ArgumentValue.FromClr(JsonSerializer.SerializeToElement("hello"), "Literal"), null, null, null, null),
            valueTypeAlias: "String",
            primaryInputIsRequired: false);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal("hello", executable.RootActivity.InputBindings["value"].LiteralValue!.Value.GetString());
    }

    [Fact]
    public async Task Placed_reusable_activity_still_rejects_an_omitted_required_input()
    {
        var compiler = PlacedReusableCompiler(authoredInput: null, valueTypeAlias: "String");

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("missing required input 'value'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Background_placement_refuses_a_reusable_activity_boundary()
    {
        var compiler = PlacedReusableCompiler(
            new WorkflowArgumentState("value", ArgumentValue.FromClr(JsonSerializer.SerializeToElement(42), "Literal"), null, null, null, null),
            executionPlacement: ActivityExecutionPlacement.Background);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("VF-BG-001", exception.Message, StringComparison.Ordinal);
        Assert.Contains("VF-BG-001 (C1):", exception.Message, StringComparison.Ordinal);
        Assert.Contains("reusable activity boundaries are not supported", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Placed_reusable_activity_compiles_codec_backed_input_policies_inline()
    {
        var compiler = PlacedReusableCompiler(
            new WorkflowArgumentState("A", ArgumentValue.FromClr(JsonSerializer.SerializeToElement(19), "Literal"), null, null, null, null),
            extraInputs:
            [
                ("Int32", new WorkflowArgumentState("B", ArgumentValue.FromClr(JsonSerializer.SerializeToElement(23), "Literal"), null, null, null, null))
            ]);
        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        var boundary = executable.RootActivity;
        Assert.Equal(DurableValueStorage.Inline, boundary.InputBindings["A"].EffectivePolicy.Storage);
        Assert.Equal(DurableValueStorage.Inline, boundary.InputBindings["B"].EffectivePolicy.Storage);
    }

    [Fact]
    public async Task Placed_reusable_activity_preserves_an_explicit_external_input_profile()
    {
        var authoredInput = new WorkflowArgumentState(
            "value",
            ArgumentValue.FromClr(JsonSerializer.SerializeToElement(19), "Literal"),
            null,
            null,
            "external-input-profile",
            null);
        var executable = await PlacedReusableCompiler(authoredInput).CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        var binding = executable.RootActivity.InputBindings["value"];

        Assert.Equal(DurableValueStorage.External, binding.EffectivePolicy.Storage);
        Assert.Equal(
            "external-input-profile",
            binding.EffectivePolicy.Metadata[ValuePolicyCombiner.StorageProfileMetadataKey]);
    }

    [Fact]
    public async Task Placed_template_profile_changes_the_consuming_workflow_identity()
    {
        var authoredInput = new WorkflowArgumentState(
            "value",
            ArgumentValue.FromClr(JsonSerializer.SerializeToElement(42), "Literal"),
            null, null, null, null);
        var request = NewRequest(DateTimeOffset.UtcNow);
        var external = await PlacedReusableCompiler(authoredInput).CompileAsync(request);
        var replaySafe = await PlacedReusableCompiler(
                authoredInput,
                templateRootProfile: Elsa.Activities.Runtime.Core.Models.SideEffectProfile.ReplaySafe)
            .CompileAsync(request);
        var replaySafeRepeat = await PlacedReusableCompiler(
                authoredInput,
                templateRootProfile: Elsa.Activities.Runtime.Core.Models.SideEffectProfile.ReplaySafe)
            .CompileAsync(request);

        Assert.Equal(external.RootActivity.ExecutableNodeId, replaySafe.RootActivity.ExecutableNodeId);
        Assert.Equal(external.RootActivity.DescriptorPayload.GetRawText(), replaySafe.RootActivity.DescriptorPayload.GetRawText());
        Assert.Equal(Elsa.Activities.Runtime.Core.Models.SideEffectProfile.External, external.RootActivity.ActivityContract!.SideEffectProfile);
        Assert.Equal(Elsa.Activities.Runtime.Core.Models.SideEffectProfile.ReplaySafe, replaySafe.RootActivity.ActivityContract!.SideEffectProfile);
        Assert.NotEqual(external.RootActivity.ActivityContract.SchemaFingerprint, replaySafe.RootActivity.ActivityContract.SchemaFingerprint);
        Assert.NotEqual(external.Identity.ArtifactHash, replaySafe.Identity.ArtifactHash);
        Assert.NotEqual(external.Identity.ArtifactId, replaySafe.Identity.ArtifactId);
        Assert.Equal(replaySafe.Identity.ArtifactHash, replaySafeRepeat.Identity.ArtifactHash);
        Assert.Equal(replaySafe.Identity.ArtifactId, replaySafeRepeat.Identity.ArtifactId);
    }

    [Fact]
    public async Task A_whole_variable_that_never_fits_a_reusable_activity_input_refuses_publication()
    {
        // The workflow variable is an Int32 (spec 1228 FR-021a).
        var compiler = PlacedReusableCompiler(
            new WorkflowArgumentState("value", ArgumentValue.FromClr(new Elsa.Expressions.Core.Models.VariableReference("caller-result", "workflow"), "Variable"), null, null, null, null),
            valueTypeAlias: "JsonObject");

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        var refusal = Assert.IsType<ValueConversionPublicationException>(exception.InnerException);
        Assert.Equal(ValueConversionRejectionReason.JsonShapeMismatch, refusal.ReasonCode);
        Assert.Equal(new ValueConversionBindingContext("use-greet", "value", ValueConversionBindingKind.Input), refusal.Binding);
    }

    [Fact]
    public async Task Placed_reusable_activity_refuses_a_secret_reference_on_its_boundary_input()
    {
        // A reusable boundary is activated by its template root, which here is not a CLR activity, so it
        // captures its inputs outside CLR activation. The input is text, so only this refusal stands in the way.
        var compiler = PlacedReusableCompiler(
            new WorkflowArgumentState(
                "value",
                ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new { name = "payments.api-key" }), "Secret"),
                null, null, null, null),
            valueTypeAlias: "String");

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Equal(
            Elsa.Workflows.Runtime.Core.Exceptions.SecretBindingDiagnostics.NonClrConsumerRefused(
                "use-greet", "value", "test.boundary").Message,
            exception.Message);
    }

    [Fact]
    public async Task Placed_reusable_activity_refuses_a_secret_reference_before_an_earlier_input_fails_conversion()
    {
        // The secret refusal runs once for the whole boundary before any input is compiled, so it wins over
        // the conversion refusal of an input that sorts before the secret one.
        var compiler = PlacedReusableCompiler(
            SecretInput("value"),
            "String",
            Elsa.Activities.Runtime.Core.Models.SideEffectProfile.External,
            extraInputs:
            [
                ("Int32", new WorkflowArgumentState(
                    "aaa",
                    ArgumentValue.FromClr(JsonSerializer.SerializeToElement("not-a-number"), "Literal"),
                    null, null, null, null))
            ]);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Equal(
            Elsa.Workflows.Runtime.Core.Exceptions.SecretBindingDiagnostics.NonClrConsumerRefused(
                "use-greet", "value", "test.boundary").Message,
            exception.Message);
    }

    [Fact]
    public async Task Placed_reusable_activity_refusal_names_the_ordinally_first_secret_input()
    {
        var compiler = PlacedReusableCompiler(
            SecretInput("value"),
            "String",
            Elsa.Activities.Runtime.Core.Models.SideEffectProfile.External,
            extraInputs: [("String", SecretInput("beta"))]);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Equal(
            Elsa.Workflows.Runtime.Core.Exceptions.SecretBindingDiagnostics.NonClrConsumerRefused(
                "use-greet", "beta", "test.boundary").Message,
            exception.Message);
    }

    private static WorkflowArgumentState SecretInput(string referenceKey) => new(
        referenceKey,
        ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new { name = "payments.api-key" }), "Secret"),
        null, null, null, null);

    /// <summary>
    /// A workflow that places one design-owned reusable activity with a primary boundary contract input <c>value</c>
    /// (Int32 unless <paramref name="valueTypeAlias"/> says otherwise), optionally authored as <paramref name="authoredInput"/>,
    /// plus one required contract input per <paramref name="extraInputs"/> entry, authored as its state and typed by its alias.
    /// </summary>
    private WorkflowExecutableCompiler PlacedReusableCompiler(
        WorkflowArgumentState? authoredInput,
        string valueTypeAlias = "Int32",
        Elsa.Activities.Runtime.Core.Models.SideEffectProfile templateRootProfile = Elsa.Activities.Runtime.Core.Models.SideEffectProfile.External,
        ActivityExecutionPlacement executionPlacement = ActivityExecutionPlacement.Inline,
        bool primaryInputIsRequired = true,
        bool primaryInputIsNullable = false,
        Elsa.Workflows.Design.Validations.Services.ScriptVariableReadResolver? readResolver = null,
        params (string TypeAlias, WorkflowArgumentState State)[] extraInputs)
    {
        var primaryInputKey = authoredInput?.ReferenceKey ?? "value";
        var primaryInputName = StringComparer.Ordinal.Equals(primaryInputKey, "value")
            ? "Value"
            : primaryInputKey;
        var contract = new DesignActivityContract("1", [new DesignActivityInputContract(
            primaryInputKey, primaryInputName, new TypeReference(valueTypeAlias), primaryInputIsRequired,
            primaryInputIsNullable, null, "elsa.json"), ..extraInputs.Select(extra => new DesignActivityInputContract(
            extra.State.ReferenceKey, extra.State.ReferenceKey, new TypeReference(extra.TypeAlias), true,
            false, null, "elsa.json"))], [new ActivityOutputContract(
            "result", "Result", new TypeReference("Int32"), true, false, "elsa.json")], []);
        var authoredInputs = extraInputs.Select(extra => extra.State).ToList();
        if (authoredInput is not null)
            authoredInputs.Insert(0, authoredInput);
        var root = new ExecutableNode(
            "local-root", "local-root", "test.boundary", "1",
            new("test.boundary", "1", JsonSerializer.SerializeToElement(new { plan = 1 })),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(),
            [new ExecutableChildSlot("Graph.Entry", [new ExecutableNode(
                "local-child", "local-child", "test.child", "1",
                new("test.child", "1", JsonSerializer.SerializeToElement(new { plan = 2 })),
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>())])],
            activityContract: BoundaryRuntimeContract(
                hasValueInput: true,
                valueTypeAlias: valueTypeAlias,
                sideEffectProfile: templateRootProfile,
                inputKey: primaryInputKey,
                inputName: primaryInputName,
                inputIsRequired: primaryInputIsRequired,
                inputIsNullable: primaryInputIsNullable,
                additionalInputs: extraInputs.Select(extra => new Elsa.Activities.Runtime.Core.Models.ActivityInputContract(
                    extra.State.ReferenceKey,
                    extra.State.ReferenceKey,
                    new ValueTypeDescriptor(extra.TypeAlias),
                    isRequired: true,
                    isNullable: false,
                    hasDefault: false,
                    defaultValue: null,
                    policy: ActivityValuePolicy.Default)).ToArray()));
        var template = new ExecutableActivityTemplate(
            "template-greet", "hash-greet", root, new Dictionary<string, WorkflowExecutableResumeTarget>(),
            [], [], [], "fingerprint", new Dictionary<string, string>(), DateTimeOffset.UnixEpoch);
        var publication = new ActivityDefinitionVersionPublication
        {
            Id = "version-greet",
            DefinitionVersionId = "version-greet",
            DefinitionId = "definition-greet",
            Version = "1.0.0",
            ActivityTypeKey = "activity.greet",
            ResolutionKind = ActivityDefinitionVersionResolutionKind.ReusableTemplateBoundary,
            Contract = contract,
            Provider = new("test", "1", JsonSerializer.SerializeToElement(new { })),
            TemplateId = template.TemplateId,
            TemplateHash = template.TemplateHash,
            SourceReferenceId = "source-greet",
            ProviderFingerprint = "fingerprint",
            DirectDependencyCount = 0,
            ClosedTemplateCount = 0,
            RuntimeRequirements = [],
            Lifecycle = ActivityDefinitionVersionLifecycle.Active
        };
        var sourceReference = new WorkflowExecutableSourceReference(
            "source-greet", template.TemplateId, "ActivityDefinitionVersion", publication.DefinitionVersionId,
            publication.Version, publication.DefinitionId, publication.DefinitionVersionId, publication.Version,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, WorkflowExecutableReferenceScope.Published,
            LayoutSidecar: new ExecutableLayoutSidecar([new(
                "layout", ActivityInvocationOrigin.Empty, template.TemplateHash,
                [new("local-root", "local-root", "local-root", 1, 2)], [])]));
        var outputTarget = new WorkflowArgumentState(
            "result",
            ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new { referenceKey = "caller-result", declaringScopeId = "workflow" }), "Variable"),
            null, null, null, null);
        return TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(
            new ActivityNode("use-greet", publication.DefinitionVersionId, authoredInputs, [outputTarget])
            {
                ExecutionPlacement = executionPlacement
            },
                variables: [new("caller-result", "CallerResult", new TypeReference("Int32"), null, null)])),
            new FakeActivityVersionStore([]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create(),
            new SinglePublicationStore(publication),
            new ReusableTemplateReader(template),
            new ReusableSourceReader(sourceReference),
            new WorkflowExecutablePlacementSidecarContext(),
            scriptVariableReadResolver: readResolver);
    }

    [Fact]
    public async Task Reusable_activity_nested_in_a_workflow_sequence_is_addressed_by_its_authored_node_id()
    {
        // #1007: consuming a reusable activity as one child inside a workflow's Sequence structure must place a
        // boundary node whose ExecutableNodeId is the authored node id the Sequence structure addresses it by.
        // Before the fix the boundary kept its content-addressed placement id, so the runtime SequenceNavigator
        // faulted at execution with "structure references missing child 'use-reusable'".
        var contract = new DesignActivityContract("1", [], [], []);
        var boundaryRoot = new ExecutableNode(
            "local-root", "local-root", "test.boundary", "1",
            new("test.boundary", "1", JsonSerializer.SerializeToElement(new { plan = 1 })),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(),
            [new ExecutableChildSlot("Graph.Entry", [new ExecutableNode(
                "local-child", "local-child", "test.child", "1",
                new("test.child", "1", JsonSerializer.SerializeToElement(new { plan = 2 })),
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>())])],
            activityContract: BoundaryRuntimeContract(hasValueInput: false));
        var template = new ExecutableActivityTemplate(
            "template-nested", "hash-nested", boundaryRoot, new Dictionary<string, WorkflowExecutableResumeTarget>(),
            [], [], [], "fingerprint", new Dictionary<string, string>(), DateTimeOffset.UnixEpoch);
        var publication = new ActivityDefinitionVersionPublication
        {
            Id = "version-nested",
            DefinitionVersionId = "version-nested",
            DefinitionId = "definition-nested",
            Version = "1.0.0",
            ActivityTypeKey = "activity.nested",
            ResolutionKind = ActivityDefinitionVersionResolutionKind.ReusableTemplateBoundary,
            Contract = contract,
            Provider = new("test", "1", JsonSerializer.SerializeToElement(new { })),
            TemplateId = template.TemplateId,
            TemplateHash = template.TemplateHash,
            SourceReferenceId = "source-nested",
            ProviderFingerprint = "fingerprint",
            DirectDependencyCount = 0,
            ClosedTemplateCount = 0,
            RuntimeRequirements = [],
            Lifecycle = ActivityDefinitionVersionLifecycle.Active
        };
        var sourceReference = new WorkflowExecutableSourceReference(
            "source-nested", template.TemplateId, "ActivityDefinitionVersion", publication.DefinitionVersionId,
            publication.Version, publication.DefinitionId, publication.DefinitionVersionId, publication.Version,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, WorkflowExecutableReferenceScope.Published,
            LayoutSidecar: new ExecutableLayoutSidecar([new(
                "layout", ActivityInvocationOrigin.Empty, template.TemplateHash,
                [new("local-root", "local-root", "local-root", 1, 2)], [])]));
        var compiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(SequenceNode(
                "root",
                [
                    new ActivityNode("use-reusable", publication.DefinitionVersionId, [], []),
                    Node("after", Text("after"))
                ]))),
            new FakeActivityVersionStore([_writeLineActivity, _sequenceActivity]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create(),
            new SinglePublicationStore(publication),
            new ReusableTemplateReader(template),
            new ReusableSourceReader(sourceReference),
            new WorkflowExecutablePlacementSidecarContext());

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal("root", executable.RootActivity.ExecutableNodeId);
        var slot = Assert.Single(executable.RootActivity.ChildSlots);
        var placedChild = slot.Activities.Single(child => StringComparer.Ordinal.Equals(child.ActivityType, "activity.nested"));
        Assert.Equal("use-reusable", placedChild.ExecutableNodeId);
        Assert.Equal("use-reusable", placedChild.AuthoredActivityId);

        // Every id the compiled Sequence structure references must resolve against a child in the slot — the exact
        // invariant the runtime SequenceNavigator enforces before executing the container.
        IReadOnlyCollection<string> orderedIds = executable.RootActivity.Structure!.Payload
            .Deserialize<SequenceExecutableStructure>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Activities;
        var childIds = slot.Activities.Select(child => child.ExecutableNodeId).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(new[] { "use-reusable", "after" }, orderedIds);
        Assert.All(orderedIds, id => Assert.Contains(id, childIds));
    }

    [Fact]
    public async Task Source_owned_flowchart_publication_compiles_authored_children_as_ordinary_structure()
    {
        var root = FlowchartNode("flowchart-0affb8fb", [Node("writeline-1a75fea9", Text("hello"))]);
        var publication = SourceOwnedPublication(
            _flowchartActivity,
            ActivityDefinitionVersionResolutionKind.AuthorableActivity);
        var compiler = CompilerWithPublication(root, publication, _writeLineActivity, _flowchartActivity);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal("flowchart-0affb8fb", executable.RootActivity.ExecutableNodeId);
        Assert.Equal(FlowchartActivity.StructureKind, executable.RootActivity.Structure?.Kind);
        Assert.Equal("writeline-1a75fea9", Assert.Single(executable.RootActivity.ChildSlots).Activities.Single().ExecutableNodeId);
    }

    /// <summary>
    /// Verifies that the compiler pins Flowchart's declared ReplaySafe profile and defaults the unmarked
    /// Test.WriteLine activity to External. The shipped WriteLine is ReplaySafe
    /// since #2581 and is not used here.
    /// </summary>
    [Fact]
    public async Task Compiler_folds_the_declared_side_effect_profile_into_the_pinned_contract()
    {
        var root = FlowchartNode("flowchart-0affb8fb", [Node("writeline-1a75fea9", Text("hello"))]);
        var publication = SourceOwnedPublication(
            _flowchartActivity,
            ActivityDefinitionVersionResolutionKind.AuthorableActivity);
        var compiler = CompilerWithPublication(root, publication, _writeLineActivity, _flowchartActivity);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal(
            Elsa.Activities.Runtime.Core.Models.SideEffectProfile.ReplaySafe,
            executable.RootActivity.ActivityContract!.SideEffectProfile);
        var writeLine = Assert.Single(executable.RootActivity.ChildSlots).Activities.Single();
        Assert.Equal(
            Elsa.Activities.Runtime.Core.Models.SideEffectProfile.External,
            writeLine.ActivityContract!.SideEffectProfile);
    }

    [Fact]
    public async Task Compiler_artifact_identity_changes_when_only_the_pinned_side_effect_profile_changes()
    {
        var workflow = WorkflowVersion(Node("write-one", Text("hello")));
        var request = NewRequest(DateTimeOffset.UtcNow);
        var external = await Compiler(workflow).CompileAsync(request);
        var externalRepeat = await Compiler(workflow).CompileAsync(request);
        var replaySafe = await Compiler(
                workflow,
                metadataEnricher: new PinnedSideEffectProfileEnricher(Elsa.Activities.Runtime.Core.Models.SideEffectProfile.ReplaySafe))
            .CompileAsync(request);

        var externalContract = external.RootActivity.ActivityContract!;
        var replaySafeContract = replaySafe.RootActivity.ActivityContract!;
        Assert.Equal(external.RootActivity.ExecutableNodeId, replaySafe.RootActivity.ExecutableNodeId);
        Assert.Equal(external.RootActivity.ActivityType, replaySafe.RootActivity.ActivityType);
        Assert.Equal(external.RootActivity.DescriptorType, replaySafe.RootActivity.DescriptorType);
        Assert.Equal(external.RootActivity.DescriptorPayload.GetRawText(), replaySafe.RootActivity.DescriptorPayload.GetRawText());
        Assert.Equal(JsonSerializer.Serialize(external.RootActivity.InputBindings), JsonSerializer.Serialize(replaySafe.RootActivity.InputBindings));
        Assert.Equal(Elsa.Activities.Runtime.Core.Models.SideEffectProfile.External, externalContract.SideEffectProfile);
        Assert.Equal(Elsa.Activities.Runtime.Core.Models.SideEffectProfile.ReplaySafe, replaySafeContract.SideEffectProfile);
        Assert.NotEqual(externalContract.SchemaFingerprint, replaySafeContract.SchemaFingerprint);
        // The pinned profile is the only behavioral input changed by the enricher.
        Assert.NotEqual(external.Identity.ArtifactHash, replaySafe.Identity.ArtifactHash);
        Assert.NotEqual(external.Identity.ArtifactId, replaySafe.Identity.ArtifactId);
        Assert.Equal(external.Identity.ArtifactHash, externalRepeat.Identity.ArtifactHash);
        Assert.Equal(external.Identity.ArtifactId, externalRepeat.Identity.ArtifactId);
        // This pre-fix value is pinned from baseline 6b36c94; it guards against leaving External on the old shared identity.
        const string preFixSharedHash = "sha256:a6e20acedd46dc3fff2408d5c6bdae3fc5ee8f34519b608f086f0563a9c544bf";
        Assert.NotEqual(preFixSharedHash, external.Identity.ArtifactHash);
        Assert.NotEqual(preFixSharedHash, replaySafe.Identity.ArtifactHash);
        var replaySafeRepeat = await Compiler(
                workflow,
                metadataEnricher: new PinnedSideEffectProfileEnricher(Elsa.Activities.Runtime.Core.Models.SideEffectProfile.ReplaySafe))
            .CompileAsync(request);
        Assert.Equal(replaySafe.Identity.ArtifactHash, replaySafeRepeat.Identity.ArtifactHash);
        Assert.Equal(replaySafe.Identity.ArtifactId, replaySafeRepeat.Identity.ArtifactId);
    }

    [Fact]
    public async Task WriteHttpResponse_candidate_profile_preserves_current_binding_families_and_pure_expression_contract()
    {
        static WorkflowArgumentState Input(string key, object? value, string expressionType) =>
            new(key, ArgumentValue.FromClr(value, expressionType), null, null, null, null);

        static Task<WorkflowExecutable> CompileAsync(
            WorkflowArgumentState input,
            IReadOnlyCollection<Elsa.Expressions.Core.Models.VariableDefinition>? variables = null,
            IReadOnlyCollection<InputDefinition>? workflowInputs = null) =>
            SecretBindingCompilerFixture.CompileAsync(
            SecretBindingCompilerFixture.Node(typeof(WriteHttpResponse), input),
            [typeof(WriteHttpResponse)],
            variables: variables,
            includeDeclaredInputDefaults: true,
            workflowInputs: workflowInputs);

        var literal = await CompileAsync(Input(nameof(WriteHttpResponse.Body), "literal-body", "Literal"));
        var objectValue = await CompileAsync(Input(
            nameof(WriteHttpResponse.Headers),
            JsonSerializer.SerializeToElement(new Dictionary<string, string[]> { ["X-Test"] = ["one", "two"] }),
            "Object"));
        var request = await CompileAsync(Input(
            nameof(WriteHttpResponse.Body),
            JsonSerializer.SerializeToElement(new { memberKey = "body" }),
            "WorkflowRequest"),
            workflowInputs: [new("body", "body", new TypeReference("String"), null, "Body", null, IsNullable: false)]);
        var variableDefinition = new Elsa.Expressions.Core.Models.VariableDefinition(
            "response-body",
            "Response Body",
            new TypeReference("String"),
            null,
            ArgumentValue.FromClr("variable-body", "Literal"));
        var variable = await CompileAsync(
            Input(
                nameof(WriteHttpResponse.Body),
                JsonSerializer.SerializeToElement(new { referenceKey = "response-body" }),
                "Variable"),
            [variableDefinition]);
        var expression = await CompileAsync(Input(nameof(WriteHttpResponse.StatusCode), "40 + 2", "JavaScript"));
        var bodyExpression = await CompileAsync(Input(nameof(WriteHttpResponse.Body), "getVariable('response-body')", "JavaScript"));

        Assert.All(
            new[] { literal, objectValue, request, variable, expression, bodyExpression },
            executable => Assert.Equal(
                Elsa.Activities.Runtime.Core.Models.SideEffectProfile.ReplaySafe,
                executable.RootActivity.ActivityContract!.SideEffectProfile));
        Assert.Equal(RuntimeInputBindingSource.Literal, literal.RootActivity.InputBindings[nameof(WriteHttpResponse.Body)].Source);
        Assert.Equal(RuntimeInputBindingSource.Literal, objectValue.RootActivity.InputBindings[nameof(WriteHttpResponse.Headers)].Source);
        Assert.Equal(
            RuntimeInputBindingSource.WorkflowRequest,
            request.RootActivity.InputBindings[nameof(WriteHttpResponse.Body)].Source);
        Assert.Equal(
            RuntimeInputBindingSource.VariableRead,
            variable.RootActivity.InputBindings[nameof(WriteHttpResponse.Body)].Source);
        var expressionBinding = expression.RootActivity.InputBindings[nameof(WriteHttpResponse.StatusCode)];
        Assert.Equal(RuntimeInputBindingSource.Expression, expressionBinding.Source);
        Assert.Equal(
            Elsa.Expressions.Core.Models.ExpressionCapabilityProfiles.BindingReadonlyV1,
            expressionBinding.Expression!.CapabilityProfile);
        Assert.Equal(
            Elsa.Expressions.Core.Models.ExpressionCapabilityProfiles.BindingReadonlyV1,
            bodyExpression.RootActivity.InputBindings[nameof(WriteHttpResponse.Body)].Expression!.CapabilityProfile);

        var statusInput = typeof(WriteHttpResponse)
            .GetProperty(nameof(WriteHttpResponse.StatusCode))!
            .GetCustomAttribute<ActivityInputAttribute>()!;
        Assert.Equal("200", statusInput.DefaultValue);
        Assert.Equal("Literal", statusInput.DefaultSyntax);
        var omittedStatusCode = literal.RootActivity.InputBindings[nameof(WriteHttpResponse.StatusCode)];
        Assert.Equal(RuntimeInputBindingSource.Literal, omittedStatusCode.Source);
        Assert.Equal(200, omittedStatusCode.Literal!.InlineValue!.Value.GetInt32());
    }

    [Fact]
    public async Task HttpEndpoint_remains_external_when_response_candidate_is_replay_safe()
    {
        var endpoint = await SecretBindingCompilerFixture.CompileAsync(
            SecretBindingCompilerFixture.Node(
                typeof(HttpEndpoint),
                new WorkflowArgumentState(nameof(HttpEndpoint.Path), ArgumentValue.FromClr("/replay-safety", "Literal"), null, null, null, null)),
            [typeof(HttpEndpoint), typeof(WriteHttpResponse)]);

        Assert.Equal(
            Elsa.Activities.Runtime.Core.Models.SideEffectProfile.External,
            endpoint.RootActivity.ActivityContract!.SideEffectProfile);

        var response = await SecretBindingCompilerFixture.CompileAsync(
            SecretBindingCompilerFixture.Node(typeof(WriteHttpResponse)),
            [typeof(HttpEndpoint), typeof(WriteHttpResponse)]);

        Assert.Equal(
            Elsa.Activities.Runtime.Core.Models.SideEffectProfile.ReplaySafe,
            response.RootActivity.ActivityContract!.SideEffectProfile);
    }

    [Theory]
    [InlineData(nameof(WriteHttpResponse.Body))]
    [InlineData(nameof(WriteHttpResponse.ContentType))]
    public async Task WriteHttpResponse_keeps_its_existing_echoed_output_secret_refusals(string inputKey)
    {
        var exception = await SecretBindingCompilerFixture.AssertRefusedAsync(
            SecretBindingCompilerFixture.Node(typeof(WriteHttpResponse), SecretBindingCompilerFixture.Secret(inputKey)),
            [typeof(WriteHttpResponse)]);

        var refusal = SecretBindingDiagnostics.SecretBindingRefused(
            SecretBindingCompilerFixture.NodeId,
            inputKey,
            SecretBindingRefusalReason.EchoedToOutput);
        Assert.Contains(refusal.Message, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(nameof(WriteHttpResponse.StatusCode))]
    [InlineData(nameof(WriteHttpResponse.Headers))]
    public async Task WriteHttpResponse_rejects_secret_fields_without_a_supported_text_conversion(string inputKey)
    {
        var exception = await SecretBindingCompilerFixture.AssertRefusedAsync(
            SecretBindingCompilerFixture.Node(typeof(WriteHttpResponse), SecretBindingCompilerFixture.Secret(inputKey)),
            [typeof(WriteHttpResponse)]);

        Assert.StartsWith("VF-COER-001:", exception.Message, StringComparison.Ordinal);
        var conversionFailure = Assert.IsType<ValueConversionPublicationException>(exception.InnerException);
        Assert.Equal(SecretBindingCompilerFixture.NodeId, conversionFailure.Binding?.NodeId);
        Assert.Equal(inputKey, conversionFailure.Binding?.ReferenceKey);
    }

    [Fact]
    public async Task Legacy_source_owned_sequence_publication_compiles_authored_children_as_ordinary_structure()
    {
        var root = SequenceNode("sequence-source-owned", [Node("write-line", Text("hello"))]);
        var publication = SourceOwnedPublication(
            _sequenceActivity,
            ActivityDefinitionVersionResolutionKind.Unspecified);
        var compiler = CompilerWithPublication(root, publication, _writeLineActivity, _sequenceActivity);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal("sequence-source-owned", executable.RootActivity.ExecutableNodeId);
        Assert.Equal(SequenceActivity.StructureKind, executable.RootActivity.Structure?.Kind);
        Assert.Equal("write-line", Assert.Single(executable.RootActivity.ChildSlots).Activities.Single().ExecutableNodeId);
    }

    [Fact]
    public async Task Reusable_template_boundary_with_authored_children_remains_rejected()
    {
        var publication = new ActivityDefinitionVersionPublication
        {
            Id = "version-reusable-with-authored-children",
            DefinitionVersionId = "version-reusable-with-authored-children",
            DefinitionId = "definition-reusable-with-authored-children",
            Version = "1.0.0",
            ActivityTypeKey = "activity.reusable",
            SourceDraftId = "draft-reusable-with-authored-children",
            Contract = new DesignActivityContract("1", [], [], []),
            Provider = new("test", "1", JsonSerializer.SerializeToElement(new { })),
            TemplateId = "template-reusable-with-authored-children",
            TemplateHash = "hash-reusable-with-authored-children",
            SourceReferenceId = "source-reusable-with-authored-children",
            ProviderFingerprint = "fingerprint",
            DirectDependencyCount = 0,
            ClosedTemplateCount = 0,
            RuntimeRequirements = []
        };
        var root = SequenceNode(
            "use-reusable-with-authored-children",
            [Node("authored-child", Text("not allowed"))],
            activityVersionId: publication.DefinitionVersionId);
        var compiler = CompilerWithPublication(root, publication);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Equal(
            "Reusable activity node 'use-reusable-with-authored-children' cannot contain authored child activities; its structure is supplied by the exact published activity template.",
            exception.Message);
    }

    [Fact]
    public async Task Reusable_output_capture_preserves_the_custom_driver_key()
    {
        var driver = new OpaqueOutputStorageDriver();
        var storageDrivers = new RuntimeDurableValueStorageDriverRegistry(
            [new JsonRuntimeDurableValueStorageDriver(), driver]);
        var contract = new DesignActivityContract(
            "1",
            [],
            [new("sum", "Sum", new TypeReference("Object"), true, false, driver.DriverKey)],
            []);
        var outputTarget = new WorkflowArgumentState(
            "sum",
            ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new { referenceKey = "caller-result" }), "Variable"),
            null, null, null, null);
        var captures = new RuntimeOutputCaptureCompiler(storageDrivers).CompileBoundaryOutputs(
            "use-reusable",
            contract.Outputs,
            [outputTarget],
            [new("caller-result", "CallerResult", new TypeReference("Object"), null, null)]);
        var root = new ExecutableNode(
            "local-root", "local-root", "test.boundary", "1",
            new("test.boundary", "1", JsonSerializer.SerializeToElement(new { plan = 1 })),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(),
            [new ExecutableChildSlot("Graph.Entry", [new ExecutableNode(
                "local-child", "local-child", "test.child", "1",
                new("test.child", "1", JsonSerializer.SerializeToElement(new { plan = 2 })),
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>())])],
            activityContract: BoundaryRuntimeContract(hasValueInput: false, outputProjectionKey: "sum"));
        var template = new ExecutableActivityTemplate(
            "template-custom", "hash-custom", root, new Dictionary<string, WorkflowExecutableResumeTarget>(),
            [], [], [], "fingerprint", new Dictionary<string, string>(), DateTimeOffset.UnixEpoch);
        var publication = new ActivityDefinitionVersionPublication
        {
            Id = "version-custom",
            DefinitionVersionId = "version-custom",
            DefinitionId = "definition-custom",
            Version = "1.0.0",
            ActivityTypeKey = "activity.custom-output",
            Contract = contract,
            Provider = new("test", "1", JsonSerializer.SerializeToElement(new { })),
            TemplateId = template.TemplateId,
            TemplateHash = template.TemplateHash,
            SourceReferenceId = "source-custom",
            ProviderFingerprint = "fingerprint",
            DirectDependencyCount = 0,
            ClosedTemplateCount = 0,
            RuntimeRequirements = []
        };
        var sourceReference = new WorkflowExecutableSourceReference(
            "source-custom", template.TemplateId, "ActivityDefinitionVersion", publication.DefinitionVersionId,
            publication.Version, publication.DefinitionId, publication.DefinitionVersionId, publication.Version,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, WorkflowExecutableReferenceScope.Published,
            LayoutSidecar: new ExecutableLayoutSidecar([new(
                "layout-custom", ActivityInvocationOrigin.Empty, template.TemplateHash,
                [new("local-root", "local-root", "local-root", 0, 0)], [])]));
        var placer = new ActivityTemplatePlacer(
            new SinglePublicationStore(publication),
            new ReusableTemplateReader(template),
            new ReusableSourceReader(sourceReference),
            new Sha256ActivityPlacementHasher(),
            _activityStructureService,
            new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create()),
            new RuntimeOutputCaptureCompiler(new RuntimeDurableValueStorageDriverRegistry([new JsonRuntimeDurableValueStorageDriver()])));
        var placed = await placer.PlaceAsync(new(
            publication,
            template,
            sourceReference,
            new ActivityInvocationOrigin([new(ActivityInvocationOriginSegmentKind.AuthoredNode, "use-reusable")]),
            publication.ActivityTypeKey,
            new Dictionary<string, RuntimeInputBinding>(),
            captures));
        Assert.Equal(driver.DriverKey, placed.Root.OutputCaptures["sum"].StorageDriverKey);
    }

    [Fact]
    public void Leaf_result_projection_output_compiles_a_workflow_scope_variable_capture()
    {
        // The ordinary leaf path lowers an authored ActivityNode.Outputs binding through the same compiler the
        // reusable-activity boundary uses, but against ActivityResultProjectionContract inputs.
        var projection = new ActivityResultProjectionContract(
            "Value",
            "value",
            new ValueTypeDescriptor("String"),
            isRequired: false,
            policy: ActivityValuePolicy.Default with { Lifecycle = ActivityValueLifecycle.Result });
        var outputTarget = new WorkflowArgumentState(
            "Value",
            ArgumentValue.FromClr(
                JsonSerializer.SerializeToElement(new { referenceKey = "orderId", declaringScopeId = "workflow" }),
                "Variable"),
            null, null, null, null,
            new AuthoredValueConversionRequest(AuthoredValueConversionMode.Auto));

        var captures = LeafOutputCompiler().CompileResultProjectionOutputs(
            "read-value",
            [projection],
            [outputTarget],
            [new("orderId", "OrderId", new TypeReference("String"), null, null)]);

        var capture = captures["Value"];
        Assert.Equal("Value", capture.OutputName);
        Assert.Equal("variable:OrderId", capture.ValueId);
        Assert.Equal("OrderId", capture.Metadata[RuntimeMetadataKeys.VariableName]);
        Assert.Equal("orderId", capture.Metadata["targetVariableReferenceKey"]);
        Assert.Equal(WellKnownRuntimeDurableValueStorageDrivers.Json, capture.StorageDriverKey);
        Assert.True(capture.CaptureOnSuccessfulCompletion);
        Assert.NotNull(capture.ConversionPlan);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Leaf_result_projection_without_an_authored_target_produces_no_capture(bool isRequired)
    {
        var projection = new ActivityResultProjectionContract(
            "Value",
            "value",
            new ValueTypeDescriptor("String"),
            isRequired: isRequired,
            policy: ActivityValuePolicy.Default with { Lifecycle = ActivityValueLifecycle.Result });

        var captures = LeafOutputCompiler().CompileResultProjectionOutputs(
            "read-value",
            [projection],
            [],
            [new("orderId", "OrderId", new TypeReference("String"), null, null)]);

        Assert.Empty(captures);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reusable_output_without_an_authored_target_produces_no_capture(bool isRequired)
    {
        var output = new ActivityOutputContract(
            "result", "Result", new TypeReference("String"), isRequired, false, "elsa.json");

        var captures = LeafOutputCompiler().CompileBoundaryOutputs("use-reusable", [output], [], []);

        Assert.Empty(captures);
    }

    [Fact]
    public void Leaf_result_projection_output_targeting_non_workflow_scope_is_rejected()
    {
        var projection = new ActivityResultProjectionContract(
            "Value",
            "value",
            new ValueTypeDescriptor("String"),
            isRequired: false,
            policy: ActivityValuePolicy.Default with { Lifecycle = ActivityValueLifecycle.Result });
        var outputTarget = new WorkflowArgumentState(
            "Value",
            ArgumentValue.FromClr(
                JsonSerializer.SerializeToElement(new { referenceKey = "orderId", declaringScopeId = "container-1" }),
                "Variable"),
            null, null, null, null);

        var exception = Assert.Throws<ArgumentException>(() => LeafOutputCompiler().CompileResultProjectionOutputs(
            "read-value",
            [projection],
            [outputTarget],
            [new("orderId", "OrderId", new TypeReference("String"), null, null)]));

        Assert.Contains("non-workflow scope 'container-1'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Leaf_result_projection_output_with_transient_resource_source_is_rejected()
    {
        var projection = new ActivityResultProjectionContract(
            "Value",
            "value",
            new ValueTypeDescriptor("String"),
            isRequired: false,
            policy: ActivityValuePolicy.Default with { Lifecycle = ActivityValueLifecycle.Result },
            sourceRepresentation: ValueRepresentation.TransientResource);
        var outputTarget = new WorkflowArgumentState(
            "Value",
            ArgumentValue.FromClr(
                JsonSerializer.SerializeToElement(new { referenceKey = "orderId", declaringScopeId = "workflow" }),
                "Variable"),
            null, null, null, null);

        var exception = Assert.Throws<ArgumentException>(() => LeafOutputCompiler().CompileResultProjectionOutputs(
            "read-value",
            [projection],
            [outputTarget],
            [new("orderId", "OrderId", new TypeReference("String"), null, null)]));

        Assert.StartsWith("VF-ACT-005", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Leaf_activity_authored_output_compiles_into_a_workflow_scope_variable_capture()
    {
        // End-to-end wiring: a single leaf CLR activity whose typed result declares an [Output] projection,
        // with an authored ActivityNode.Outputs binding, must publish a RuntimeOutputCapture on its node.
        var registry = TestWellKnownTypeRegistry.Create();
        var alias = TypeAliasConvention.CanonicalAlias(typeof(OutputProducingActivity));
        registry.RegisterType(typeof(OutputProducingActivity), alias);
        var activityVersion = ClrActivityVersion("activity-output-producer", "Test.OutputProducer", alias);
        var outputTarget = new WorkflowArgumentState(
            "Value",
            ArgumentValue.FromClr(
                JsonSerializer.SerializeToElement(new { referenceKey = "orderId", declaringScopeId = "workflow" }),
                "Variable"),
            null, null, null, null);
        var root = new ActivityNode("read-value", activityVersion.Id, [], [outputTarget]);
        var compiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(
                root,
                variables: [new("orderId", "OrderId", new TypeReference("String"), null, null)])),
            new FakeActivityVersionStore([activityVersion]),
            _activityStructureService,
            registry);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var capture = executable.RootActivity.OutputCaptures["Value"];
        Assert.Equal("variable:OrderId", capture.ValueId);
        Assert.Equal("OrderId", capture.Metadata[RuntimeMetadataKeys.VariableName]);
        Assert.True(capture.CaptureOnSuccessfulCompletion);
        Assert.Contains(
            new RuntimeStorageDriverRequirement(WellKnownRuntimeDurableValueStorageDrivers.Json),
            executable.StorageDriverRequirements);
    }

    [Fact]
    public async Task Intrinsic_activity_result_binding_preserves_explicit_none()
    {
        var registry = TestWellKnownTypeRegistry.Create();
        var alias = TypeAliasConvention.CanonicalAlias(typeof(OutputProducingActivity));
        registry.RegisterType(typeof(OutputProducingActivity), alias);
        registry.RegisterType(typeof(SequenceActivity), typeof(SequenceActivity).FullName!);
        var sourceVersion = ClrActivityVersion("activity-output-producer", "Test.OutputProducer", alias);
        sourceVersion.Outputs = [new("Value", "Value", new TypeReference("String"), null, "Value", null, false)];
        var source = new ActivityNode("producer", sourceVersion.Id, [], []);
        var set = DynamicSetIntrinsicNode("set-text", "text", new { producerNodeId = "producer", projectionKey = "Value" }, "ActivityResult");
        set = set with { Inputs = [set.Inputs.Single() with { Conversion = new(AuthoredValueConversionMode.None) }] };
        var workflow = WorkflowVersion(SequenceNode("root", [source, set]),
            variables: [new("text", "Text", new TypeReference("String"), null, null)]);
        var compiler = TestCompiler.Create(new FakeVersionStore(workflow), new FakeActivityVersionStore([sourceVersion, _sequenceActivity]),
            _activityStructureService, registry);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal(ValueConversionMode.None, executable.NodesById["set-text"].InputBindings["value"].ConversionPlan!.Mode);
    }

    [Theory]
    [InlineData("$result", "Any", "Test.RegistryLaunchResult")]
    [InlineData("ChildId", "String", "String")]
    public async Task Registered_result_selection_pins_the_stored_contract(string projection, string target, string source)
    {
        var compiler = await RegisteredResultCompiler(projection, target);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var contract = Assert.IsType<Elsa.Activities.Runtime.Core.Models.ActivityContract>(executable.NodesById["launch"].ActivityContract);
        Assert.Equal("1.2.0", contract.ContractVersion);
        Assert.Equal("elsa.activity-registry", contract.DescriptorKind);
        Assert.Equal("Test.RegistryLaunchResult", contract.Result.Type.Alias);
        Assert.True(contract.Result.IsRequired);
        var input = Assert.Single(contract.Inputs).Value;
        Assert.True(input.IsRequired);
        Assert.False(input.IsNullable);
        Assert.Equal("String", input.Type.Alias);
        Assert.Equal("Done", Assert.Single(contract.Outcomes));
        var member = Assert.Single(contract.Result.Projections).Value;
        Assert.Equal("ChildId", member.Key);
        Assert.Equal("childId", member.Path);
        Assert.Equal("String", member.Type.Alias);
        Assert.True(member.IsRequired);
        Assert.Equal(ValueRepresentation.TextValue, member.EffectiveSourceRepresentation);
        Assert.Equal(ActivityValueLifecycle.Result, contract.Result.Policy.Lifecycle);

        var read = executable.NodesById["observe"].InputBindings["value"];
        Assert.Equal(projection, read.ActivityResult?.ProjectionKey);
        Assert.Equal(source, read.ConversionPlan?.SourceType.Alias);
    }

    [Fact]
    public async Task Registered_result_selection_refuses_an_undeclared_projection()
    {
        var compiler = await RegisteredResultCompiler("Unknown", "String");

        var error = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        var refusal = Assert.IsType<ActivityDataSelectionRejectedException>(error.InnerException);
        Assert.Contains(refusal.Findings, finding => finding.Type == "ActivityData/UnknownProjection");
    }

    [Fact]
    public async Task Registry_source_root_accepts_a_descriptor_written_by_the_catalog_payload_serializer()
    {
        var version = await RegisteredResultVersion();
        var compiler = RegistryNodeCompiler();

        var root = compiler.CompileSourceOwnedRoot(version);

        Assert.Equal("1.2.0", root.ActivityTypeVersion);
        Assert.Equal("Test.RegistryLaunchResult", root.ActivityContract!.Result.Type.Alias);
    }

    [Fact]
    public async Task Registry_source_root_refuses_a_descriptor_for_another_version()
    {
        var version = await RegisteredResultVersion("1.0.0");
        var compiler = RegistryNodeCompiler();

        var error = Assert.Throws<ArgumentException>(() => compiler.CompileSourceOwnedRoot(version));

        Assert.Contains("invalid registered descriptor", error.Message, StringComparison.Ordinal);
    }

    private ExecutableNodeCompiler RegistryNodeCompiler()
    {
        var types = TestWellKnownTypeRegistry.Create();
        return new(_activityStructureService, types, new RuntimeInputBindingCompiler(types), LeafOutputCompiler());
    }

    private async Task<WorkflowExecutableCompiler> RegisteredResultCompiler(string projection, string alias)
    {
        var registered = await RegisteredResultVersion();
        var producer = new ActivityNode("launch", registered.Id,
            [new WorkflowArgumentState("Target", ArgumentValue.FromClr("published-child", "Literal"), null, null, null, null)], []);
        var observe = DynamicSetIntrinsicNode("observe", "observed",
            new { producerNodeId = "launch", projectionKey = projection }, "ActivityResult");
        var initial = JsonSerializer.Deserialize<JsonElement>(alias == "Any" ? "{}" : "\"initial\"");
        var workflow = WorkflowVersion(SequenceNode("root", [producer, observe]),
            variables: [new("observed", "Observed", new(alias), null, new ArgumentValue(initial, "Literal"))]);
        var types = TestWellKnownTypeRegistry.Create();
        types.RegisterType(typeof(SequenceActivity), typeof(SequenceActivity).FullName!);
        return TestCompiler.Create(new FakeVersionStore(workflow), new FakeActivityVersionStore([registered, _sequenceActivity]),
            _activityStructureService, types);
    }

    private static async Task<ActivityDefinitionVersion> RegisteredResultVersion(string descriptorVersion = "1.2.0")
    {
        var services = SerializationServices.Compose();
        new EventsFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
            foreach (var task in scope.ServiceProvider.GetServices<IStartupTask>())
                await task.ExecuteAsync(CancellationToken.None);

        var descriptor = new Elsa.Activities.ActivityDescriptor(
            "Test.RegistryLaunch", descriptorVersion, Elsa.Activities.ActivityKind.Leaf,
            [new("Target", "String", Required: true, WorkflowReference: true)],
            [new("ChildId", "String", "childId", SourceRepresentation: ValueRepresentation.TypedValue)],
            ["Done"], [], null, IsTrigger: false, Elsa.Activities.SideEffectProfile.External, EffectFree: false,
            WaitsOnTimerOnly: false, Background: null, new("Registry Launch"))
        {
            Result = new("Test.RegistryLaunchResult")
        };
        var payload = provider.GetRequiredService<IPayloadSerializer>().SerializeToElement(descriptor);
        Assert.Equal("Leaf", payload.GetProperty("kind").GetString());
        Assert.Equal("External", payload.GetProperty("sideEffects").GetString());
        Assert.Equal("TypedValue", payload.GetProperty("outputs")[0].GetProperty("sourceRepresentation").GetString());

        return new("1.2.0", "registry-launch")
        {
            Id = "registry-launch-version",
            Definition = new ActivityDefinition { Id = "registry-launch", ActivityTypeKey = "Test.RegistryLaunch", Category = "Test" },
            ProviderKey = "elsa.activity-registry",
            ConsumerKey = "elsa.activity-registry",
            ProviderSchemaVersion = "1",
            ConsumerSchemaVersion = "1",
            DescriptorPayload = payload,
            Inputs = [new("Target", "Target", new("String"), null, "Target", null, IsNullable: false, IsRequired: true)],
            Outputs = [new("ChildId", "ChildId", new("String"), null, "Child ID", null, IsNullable: false, IsRequired: true,
                SourceRepresentation: ValueRepresentation.TextValue)]
        };
    }

    private static RuntimeOutputCaptureCompiler LeafOutputCompiler() =>
        new(new RuntimeDurableValueStorageDriverRegistry([new JsonRuntimeDurableValueStorageDriver()]));

    // A leaf CLR activity whose typed result record declares a stable [Output] projection, so the publish-time
    // contract build produces an ActivityResultProjectionContract the output-capture compiler can bind to.
    public sealed record OutputProducingResult
    {
        [Output(Key = "Value")]
        public string Value { get; init; } = string.Empty;
    }

    private sealed class OutputProducingActivity : Activity<OutputProducingResult>
    {
        protected override ValueTask<ActivityTransition<OutputProducingResult>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(new OutputProducingResult { Value = "produced" }));
    }

    [Fact]
    public async Task Compiler_applies_event_collected_node_metadata_before_executable_assembly()
    {
        var workflowVersion = WorkflowVersion(Node("write-one", Text("hello")));
        var compiler = TestCompiler.Create(
            new FakeVersionStore(workflowVersion),
            new FakeActivityVersionStore([_writeLineActivity]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create(),
            metadataEnricher: MetadataEnricher(new FixedMetadataSource("write-one", "runtime.pin", "pinned-value")));

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal("pinned-value", executable.RootActivity.Metadata["runtime.pin"]);
    }

    [Fact]
    public async Task Metadata_enrichment_preserves_pinned_activity_contracts()
    {
        var workflowVersion = WorkflowVersion(Node("write-one", Text("hello")));
        var compiler = TestCompiler.Create(
            new FakeVersionStore(workflowVersion),
            new FakeActivityVersionStore([_writeLineActivity]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create(),
            metadataEnricher: MetadataEnricher(new FixedMetadataSource("write-one", "runtime.pin", "pinned-value")));

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        // The enricher rebuilds every node to merge metadata claims; the rebuild must carry the pinned
        // activity contract through, or the runtime start handler faults with VF-ACT-001 on dispatch.
        Assert.Equal("pinned-value", executable.RootActivity.Metadata["runtime.pin"]);
        Assert.NotNull(executable.RootActivity.ActivityContract);
    }

    [Fact]
    public async Task Clr_node_with_unresolvable_type_alias_fails_publication()
    {
        var ghost = GhostAliasActivityVersion();
        var compiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(new ActivityNode("write-ghost", ghost.Id, [], []))),
            new FakeActivityVersionStore([ghost]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create());

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("VF-ACT-001", exception.Message, StringComparison.Ordinal);
        Assert.Contains("write-ghost", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Test.UnregisteredActivity", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Clr_node_without_a_typed_result_fails_publication()
    {
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(typeof(ContractlessActivity), TypeAliasConvention.CanonicalAlias(typeof(ContractlessActivity)));
        var contractless = ContractlessActivityVersion();
        var compiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(new ActivityNode("run-contractless", contractless.Id, [], []))),
            new FakeActivityVersionStore([contractless]),
            _activityStructureService,
            registry);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("VF-ACT-001", exception.Message, StringComparison.Ordinal);
        Assert.Contains("run-contractless", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enrichment_that_drops_pinned_contracts_fails_publication()
    {
        // The VF-ACT-001 gate runs on the final tree, so a metadata enricher that rebuilds nodes without
        // their pinned contracts is caught at publish time instead of poisoning runtime dispatch.
        var workflowVersion = WorkflowVersion(Node("write-one", Text("hello")));
        var compiler = TestCompiler.Create(
            new FakeVersionStore(workflowVersion),
            new FakeActivityVersionStore([_writeLineActivity]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create(),
            metadataEnricher: new ContractStrippingEnricher());

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("VF-ACT-001", exception.Message, StringComparison.Ordinal);
        Assert.Contains("write-one", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Metadata_enrichment_preserves_intrinsic_identity()
    {
        var value = new RuntimeInputBinding(
            WorkflowIntrinsicInputKeys.Value,
            new ValueTypeDescriptor("System.String"),
            ValueProtectionPolicy.InstanceInline,
            RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(
                new ValueTypeDescriptor("System.String"),
                JsonSerializer.SerializeToElement("updated"),
                ValueProtectionPolicy.InstanceInline));
        var intrinsic = new ExecutableNode(
            "node-set", "set", "elsa.intrinsic.set", "1.0.0",
            new RuntimeActivityDescriptor("intrinsic", "1", JsonSerializer.SerializeToElement(new { })),
            new Dictionary<string, RuntimeInputBinding> { [value.InputName] = value },
            new Dictionary<string, string>(),
            intrinsicKind: WorkflowIntrinsicKind.Set,
            intrinsicVariable: new RuntimeVariableReference("target", "scope-root"));
        var root = new ExecutableNode(
            "root", "root", "test.container", "1.0.0",
            new RuntimeActivityDescriptor("test.container", "1", JsonSerializer.SerializeToElement(new { })),
            new Dictionary<string, RuntimeInputBinding>(),
            new Dictionary<string, string>(),
            childSlots: [new ExecutableChildSlot("Body", [intrinsic])]);
        var source = new WorkflowExecutableCompileSource(
            "definition-1", "version-1", "1.0.0",
            new WorkflowDefinitionState([], null, [], [], null),
            "WorkflowDefinitionVersion", "version-1", null);

        var enrichment = await MetadataEnricher(new FixedMetadataSource("node-set", "runtime.pin", "pinned-value"))
            .EnrichCompilationAsync(NewRequest(DateTimeOffset.UtcNow), source, root);

        var enriched = Assert.Single(Assert.Single(enrichment.RootActivity.ChildSlots).Activities);
        Assert.Equal("pinned-value", enriched.Metadata["runtime.pin"]);
        Assert.Equal(WorkflowIntrinsicKind.Set, enriched.IntrinsicKind);
        Assert.Equal("target", enriched.IntrinsicVariable?.VariableKey);
    }

    [Fact]
    public async Task Compiler_projects_canonical_versioned_workflow_input_contract_into_behavioral_hash()
    {
        var first = WorkflowVersion(
            Node("write-one", Text("hello")),
            [
                WorkflowInput("zeta", new TypeReference("String"), isRequired: false),
                WorkflowInput(
                    "alpha",
                    new TypeReference("Object"),
                    isRequired: false,
                    JsonSerializer.SerializeToElement(new { b = 2, a = 1 }),
                    "Literal")
            ]);
        var reordered = WorkflowVersion(
            Node("write-one", Text("hello")),
            [
                WorkflowInput(
                    "alpha",
                    new TypeReference("Object"),
                    isRequired: false,
                    JsonSerializer.SerializeToElement(new { a = 1, b = 2 }),
                    "Literal"),
                WorkflowInput("zeta", new TypeReference("String"), isRequired: false)
            ]);
        var changed = WorkflowVersion(
            Node("write-one", Text("hello")),
            [WorkflowInput("zeta", new TypeReference("Int32"), isRequired: false)]);

        var firstExecutable = await Compiler(first).CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        var reorderedExecutable = await Compiler(reordered).CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        var changedExecutable = await Compiler(changed).CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal(WorkflowExecutableInputContract.CurrentVersion, firstExecutable.InputContract!.Version);
        Assert.Equal(["alpha", "zeta"], firstExecutable.InputContract.Inputs.Select(input => input.Name));
        Assert.Equal(firstExecutable.Identity.ArtifactHash, reorderedExecutable.Identity.ArtifactHash);
        Assert.NotEqual(firstExecutable.Identity.ArtifactHash, changedExecutable.Identity.ArtifactHash);
    }

    [Fact]
    public async Task Structured_behavioral_hash_distinguishes_values_that_contain_legacy_delimiters()
    {
        var executable = await Compiler(WorkflowVersion(Node("write-one", Text("hello"))))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        var hasher = new WorkflowExecutableHasher();
        var singleEncodedInput = new WorkflowExecutableInputContract(
            WorkflowExecutableInputContract.CurrentVersion,
            [new WorkflowDeclaredInput("a:String:Single:False:<none>|b", new TypeReference("String"), false)]);
        var separateInputs = new WorkflowExecutableInputContract(
            WorkflowExecutableInputContract.CurrentVersion,
            [
                new WorkflowDeclaredInput("a", new TypeReference("String"), false),
                new WorkflowDeclaredInput("b", new TypeReference("String"), false)
            ]);
        var singleEncodedNode = new WorkflowExecutableDependency("child", "sha256:child", ["a,b"]);
        var separateNodes = new WorkflowExecutableDependency("child", "sha256:child", ["a", "b"]);

        var singleInputHash = hasher.ComputeHash(executable.RootActivity, singleEncodedInput, []);
        var separateInputHash = hasher.ComputeHash(executable.RootActivity, separateInputs, []);
        var singleNodeHash = hasher.ComputeHash(executable.RootActivity, executable.InputContract!, [singleEncodedNode]);
        var separateNodeHash = hasher.ComputeHash(executable.RootActivity, executable.InputContract!, [separateNodes]);

        Assert.NotEqual(singleInputHash, separateInputHash);
        Assert.NotEqual(singleNodeHash, separateNodeHash);
    }

    [Fact]
    public async Task Structured_behavioral_hash_distinguishes_absent_default_from_explicit_json_null()
    {
        var executable = await Compiler(WorkflowVersion(Node("write-one", Text("hello"))))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        var hasher = new WorkflowExecutableHasher();
        var absentDefault = new WorkflowExecutableInputContract(
            WorkflowExecutableInputContract.CurrentVersion,
            [new WorkflowDeclaredInput("value", new TypeReference("Object"), false)]);
        var explicitNullDefault = new WorkflowExecutableInputContract(
            WorkflowExecutableInputContract.CurrentVersion,
            [new WorkflowDeclaredInput("value", new TypeReference("Object"), false, JsonSerializer.SerializeToElement<object?>(null))]);

        var absentHash = hasher.ComputeHash(executable.RootActivity, absentDefault, []);
        var explicitNullHash = hasher.ComputeHash(executable.RootActivity, explicitNullDefault, []);

        Assert.NotEqual(absentHash, explicitNullHash);
    }

    [Fact]
    public async Task Compiler_assembles_canonical_direct_dependencies_and_hashes_child_behavior()
    {
        var workflow = WorkflowVersion(SequenceNode("sequence", [Node("dispatch-b"), Node("dispatch-a")]));
        var first = TestCompiler.Create(
            new FakeVersionStore(workflow),
            new FakeActivityVersionStore([_writeLineActivity, _sequenceActivity]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create(),
            metadataEnricher: MetadataEnricher(new FixedDependencySource(
            [
                new ExecutableDependencyClaim("dispatch-b", "child", "sha256:one"),
                new ExecutableDependencyClaim("dispatch-a", "child", "sha256:one")
            ])));
        var reordered = TestCompiler.Create(
            new FakeVersionStore(workflow),
            new FakeActivityVersionStore([_writeLineActivity, _sequenceActivity]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create(),
            metadataEnricher: MetadataEnricher(new FixedDependencySource(
            [
                new ExecutableDependencyClaim("dispatch-a", "child", "sha256:one"),
                new ExecutableDependencyClaim("dispatch-b", "child", "sha256:one")
            ])));
        var changed = TestCompiler.Create(
            new FakeVersionStore(workflow),
            new FakeActivityVersionStore([_writeLineActivity, _sequenceActivity]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create(),
            metadataEnricher: MetadataEnricher(new FixedDependencySource(
                [new ExecutableDependencyClaim("dispatch-a", "child", "sha256:two")])));

        var firstExecutable = await first.CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        var reorderedExecutable = await reordered.CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        var changedExecutable = await changed.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var dependency = Assert.Single(firstExecutable.Dependencies);
        Assert.Equal("child", dependency.ArtifactId);
        Assert.Equal("sha256:one", dependency.ArtifactHash);
        Assert.Equal(["dispatch-a", "dispatch-b"], dependency.DispatchNodeIds);
        Assert.Equal(firstExecutable.Identity.ArtifactHash, reorderedExecutable.Identity.ArtifactHash);
        Assert.NotEqual(firstExecutable.Identity.ArtifactHash, changedExecutable.Identity.ArtifactHash);
    }

    [Fact]
    public async Task Compiler_canonicalizes_duplicate_exact_node_dependency_claims()
    {
        var workflow = WorkflowVersion(SequenceNode("sequence", [Node("dispatch-b"), Node("dispatch-a")]));
        var unique = await CompileWithDependenciesAsync(
            workflow,
            [
                new ExecutableDependencyClaim("dispatch-a", "child", "sha256:child"),
                new ExecutableDependencyClaim("dispatch-b", "child", "sha256:child")
            ]);
        var duplicated = await CompileWithDependenciesAsync(
            workflow,
            [
                new ExecutableDependencyClaim("dispatch-b", "child", "sha256:child"),
                new ExecutableDependencyClaim("dispatch-a", "child", "sha256:child"),
                new ExecutableDependencyClaim("dispatch-a", "child", "sha256:child"),
                new ExecutableDependencyClaim("dispatch-b", "child", "sha256:child")
            ]);

        var dependency = Assert.Single(duplicated.Dependencies);
        Assert.Equal(["dispatch-a", "dispatch-b"], dependency.DispatchNodeIds);
        Assert.Equal(unique.Identity.ArtifactHash, duplicated.Identity.ArtifactHash);
    }

    [Fact]
    public async Task Compiler_produces_same_parent_hash_for_equivalent_shared_diamond_orders()
    {
        var shared = await Compiler(WorkflowVersion(Node("shared", Text("shared behavior"))))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        var left = await CompileWithDependenciesAsync(
            WorkflowVersion(Node("left", Text("left behavior"))),
            [new ExecutableDependencyClaim("left", shared.Identity.ArtifactId, shared.Identity.ArtifactHash)]);
        var right = await CompileWithDependenciesAsync(
            WorkflowVersion(Node("right", Text("right behavior"))),
            [new ExecutableDependencyClaim("right", shared.Identity.ArtifactId, shared.Identity.ArtifactHash)]);
        var parentWorkflow = WorkflowVersion(SequenceNode(
            "parent",
            [Node("dispatch-left"), Node("dispatch-right")]));

        var leftFirst = await CompileWithDependenciesAsync(
            parentWorkflow,
            [
                new ExecutableDependencyClaim("dispatch-left", left.Identity.ArtifactId, left.Identity.ArtifactHash),
                new ExecutableDependencyClaim("dispatch-right", right.Identity.ArtifactId, right.Identity.ArtifactHash)
            ]);
        var rightFirst = await CompileWithDependenciesAsync(
            parentWorkflow,
            [
                new ExecutableDependencyClaim("dispatch-right", right.Identity.ArtifactId, right.Identity.ArtifactHash),
                new ExecutableDependencyClaim("dispatch-left", left.Identity.ArtifactId, left.Identity.ArtifactHash)
            ]);

        Assert.Equal(2, leftFirst.Dependencies.Count);
        Assert.Equal(leftFirst.Identity.ArtifactHash, rightFirst.Identity.ArtifactHash);
    }

    [Fact]
    public async Task Grandchild_behavior_change_propagates_through_child_hash_into_parent_hash()
    {
        var firstGrandchild = await Compiler(WorkflowVersion(Node("grandchild", Text("first behavior"))))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        var changedGrandchild = await Compiler(WorkflowVersion(Node("grandchild", Text("changed behavior"))))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        var childWorkflow = WorkflowVersion(Node("dispatch-grandchild"));
        var firstChild = await CompileWithDependenciesAsync(
            childWorkflow,
            [new ExecutableDependencyClaim(
                "dispatch-grandchild",
                firstGrandchild.Identity.ArtifactId,
                firstGrandchild.Identity.ArtifactHash)]);
        var changedChild = await CompileWithDependenciesAsync(
            childWorkflow,
            [new ExecutableDependencyClaim(
                "dispatch-grandchild",
                changedGrandchild.Identity.ArtifactId,
                changedGrandchild.Identity.ArtifactHash)]);
        var parentWorkflow = WorkflowVersion(Node("dispatch-child"));
        var firstParent = await CompileWithDependenciesAsync(
            parentWorkflow,
            [new ExecutableDependencyClaim(
                "dispatch-child",
                firstChild.Identity.ArtifactId,
                firstChild.Identity.ArtifactHash)]);
        var changedParent = await CompileWithDependenciesAsync(
            parentWorkflow,
            [new ExecutableDependencyClaim(
                "dispatch-child",
                changedChild.Identity.ArtifactId,
                changedChild.Identity.ArtifactHash)]);

        Assert.NotEqual(firstGrandchild.Identity.ArtifactHash, changedGrandchild.Identity.ArtifactHash);
        Assert.NotEqual(firstChild.Identity.ArtifactHash, changedChild.Identity.ArtifactHash);
        Assert.NotEqual(firstParent.Identity.ArtifactHash, changedParent.Identity.ArtifactHash);
    }

    [Fact]
    public async Task Pinned_child_dependency_profile_change_propagates_into_parent_identity()
    {
        var childWorkflow = WorkflowVersion(Node("child", Text("same behavior")));
        var request = NewRequest(DateTimeOffset.UtcNow);
        var externalChild = await Compiler(childWorkflow).CompileAsync(request);
        var replaySafeChild = await Compiler(
                childWorkflow,
                metadataEnricher: new PinnedSideEffectProfileEnricher(Elsa.Activities.Runtime.Core.Models.SideEffectProfile.ReplaySafe))
            .CompileAsync(request);
        var parentWorkflow = WorkflowVersion(Node("dispatch-child"));
        var externalParent = await CompileWithDependenciesAsync(
            parentWorkflow,
            [new ExecutableDependencyClaim("dispatch-child", externalChild.Identity.ArtifactId, externalChild.Identity.ArtifactHash)]);
        var replaySafeParent = await CompileWithDependenciesAsync(
            parentWorkflow,
            [new ExecutableDependencyClaim("dispatch-child", replaySafeChild.Identity.ArtifactId, replaySafeChild.Identity.ArtifactHash)]);

        Assert.Equal(externalChild.RootActivity.ExecutableNodeId, replaySafeChild.RootActivity.ExecutableNodeId);
        Assert.Equal(Elsa.Activities.Runtime.Core.Models.SideEffectProfile.External, externalChild.RootActivity.ActivityContract!.SideEffectProfile);
        Assert.Equal(Elsa.Activities.Runtime.Core.Models.SideEffectProfile.ReplaySafe, replaySafeChild.RootActivity.ActivityContract!.SideEffectProfile);
        Assert.NotEqual(externalChild.Identity.ArtifactHash, replaySafeChild.Identity.ArtifactHash);
        Assert.NotEqual(externalChild.Identity.ArtifactId, replaySafeChild.Identity.ArtifactId);
        Assert.Equal(externalParent.RootActivity.ExecutableNodeId, replaySafeParent.RootActivity.ExecutableNodeId);
        Assert.NotEqual(externalParent.Identity.ArtifactHash, replaySafeParent.Identity.ArtifactHash);
        Assert.NotEqual(externalParent.Identity.ArtifactId, replaySafeParent.Identity.ArtifactId);
    }

    [Fact]
    public async Task Compiler_rejects_a_malformed_stored_exact_artifact_cycle_with_a_deterministic_full_identity_path()
    {
        var store = new InMemoryWorkflowExecutableStore();
        var firstIdentity = StoredIdentity("artifact-a", "sha256:a");
        var secondIdentity = StoredIdentity("artifact-b", "sha256:b");
        await store.SaveAsync(StoredExecutable(
            firstIdentity,
            new WorkflowExecutableDependency(secondIdentity.ArtifactId, secondIdentity.ArtifactHash, ["node-root"])));
        await store.SaveAsync(StoredExecutable(
            secondIdentity,
            new WorkflowExecutableDependency(firstIdentity.ArtifactId, firstIdentity.ArtifactHash, ["node-root"])));
        var compiler = ValidatedDependencyCompiler(
            WorkflowVersion(Node("dispatch-child")),
            [new ExecutableDependencyClaim("dispatch-child", firstIdentity.ArtifactId, firstIdentity.ArtifactHash)],
            store);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        var graphFailure = Assert.IsType<WorkflowExecutableDependencyGraphException>(exception.InnerException);
        Assert.Equal(WorkflowExecutableDependencyGraphFailureKind.Cycle, graphFailure.Kind);
        Assert.Contains("artifact-a@sha256:a -> artifact-b@sha256:b -> artifact-a@sha256:a", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Compiler_rejects_candidate_full_identity_recurrence_in_a_stored_child_closure()
    {
        var childIdentity = StoredIdentity("artifact-child", "sha256:child");
        var workflow = WorkflowVersion(Node("dispatch-child"));
        var claims = new[] { new ExecutableDependencyClaim("dispatch-child", childIdentity.ArtifactId, childIdentity.ArtifactHash) };
        var candidate = await CompileWithDependenciesAsync(workflow, claims);
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(StoredExecutable(candidate.Identity));
        await store.SaveAsync(StoredExecutable(
            childIdentity,
            new WorkflowExecutableDependency(
                candidate.Identity.ArtifactId,
                candidate.Identity.ArtifactHash,
                ["node-root"])));

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            ValidatedDependencyCompiler(workflow, claims, store)
                .CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains(candidate.Identity.ArtifactId, exception.Message, StringComparison.Ordinal);
        Assert.Contains(candidate.Identity.ArtifactHash, exception.Message, StringComparison.Ordinal);
        Assert.Contains("recurs", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            $"artifact-child@sha256:child -> {candidate.Identity.ArtifactId}@{candidate.Identity.ArtifactHash}",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Compiler_rejects_a_truncated_dependency_artifact_id_instead_of_prefix_matching()
    {
        var store = new InMemoryWorkflowExecutableStore();
        var childIdentity = StoredIdentity("artifact-abcdef", "sha256:child-full");
        await store.SaveAsync(StoredExecutable(childIdentity));
        var compiler = ValidatedDependencyCompiler(
            WorkflowVersion(Node("dispatch-child")),
            [new ExecutableDependencyClaim("dispatch-child", "artifact-abc", childIdentity.ArtifactHash)],
            store);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        var graphFailure = Assert.IsType<WorkflowExecutableDependencyGraphException>(exception.InnerException);
        Assert.Equal(WorkflowExecutableDependencyGraphFailureKind.MissingArtifact, graphFailure.Kind);
        Assert.Contains("artifact-abc@sha256:child-full", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Compiler_rejects_a_dependency_hash_mismatch_without_truncated_hash_matching()
    {
        var store = new InMemoryWorkflowExecutableStore();
        var childIdentity = StoredIdentity("artifact-child", "sha256:child-full-hash");
        await store.SaveAsync(StoredExecutable(childIdentity));
        var compiler = ValidatedDependencyCompiler(
            WorkflowVersion(Node("dispatch-child")),
            [new ExecutableDependencyClaim("dispatch-child", childIdentity.ArtifactId, "sha256:child")],
            store);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        var graphFailure = Assert.IsType<WorkflowExecutableDependencyGraphException>(exception.InnerException);
        Assert.Equal(WorkflowExecutableDependencyGraphFailureKind.HashMismatch, graphFailure.Kind);
        Assert.Contains("sha256:child-full-hash", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Compiler_allows_same_definition_dependency_when_the_full_artifact_identity_is_different()
    {
        var store = new InMemoryWorkflowExecutableStore();
        var olderIdentity = StoredIdentity(
            "artifact-older",
            "sha256:older",
            definitionId: "definition-1",
            definitionVersionId: "version-older");
        await store.SaveAsync(StoredExecutable(olderIdentity));
        var compiler = ValidatedDependencyCompiler(
            WorkflowVersion(Node("dispatch-older")),
            [new ExecutableDependencyClaim("dispatch-older", olderIdentity.ArtifactId, olderIdentity.ArtifactHash)],
            store);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal("definition-1", executable.Identity.DefinitionId);
        Assert.NotEqual(olderIdentity.ArtifactId, executable.Identity.ArtifactId);
        Assert.Equal(olderIdentity.ArtifactId, Assert.Single(executable.Dependencies).ArtifactId);
    }

    [Fact]
    public async Task Compiler_rejects_non_literal_workflow_input_defaults()
    {
        var workflow = WorkflowVersion(
            Node("write-one"),
            [WorkflowInput(
                "message",
                new TypeReference("String"),
                isRequired: false,
                JsonSerializer.SerializeToElement("expression"),
                "JavaScript")]);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            Compiler(workflow).CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("unsupported default syntax", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LegacyClrTriggerCatalogRow_CompilesWithDeclaredIdentityAndTriggerExecutionType()
    {
        var compiler = Compiler(WorkflowVersion(new ActivityNode("legacy-trigger", "activity-legacy-trigger", [], [])));

        var executable = await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: DateTimeOffset.UtcNow,
            PublishedAt: DateTimeOffset.UtcNow,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-"));

        Assert.Equal(LegacyTriggerActivity.ActivityType, executable.RootActivity.ActivityType);
        Assert.Equal("Trigger", executable.RootActivity.Metadata[TriggerNodeMetadata.ExecutionTypeKey]);
    }

    public static TheoryData<Type, string?> StructuralFaultHandlingCases => new()
    {
        { typeof(ChildFaultHandlingProbe), RuntimeMetadataKeys.StructuralFaultHandlingChild },
        { typeof(DescendantFaultHandlingProbe), RuntimeMetadataKeys.StructuralFaultHandlingDescendant },
        { typeof(LegacyTriggerActivity), null }
    };

    [Theory]
    [MemberData(nameof(StructuralFaultHandlingCases))]
    public async Task The_node_carries_how_it_handles_faults_below_it_only_when_it_handles_them(Type activityType, string? expected)
    {
        var activityVersion = LegacyTriggerActivityVersion(activityType);
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(activityType, TypeAliasConvention.CanonicalAlias(activityType));
        var compiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(new ActivityNode("node", activityVersion.Id, [], []))),
            new FakeActivityVersionStore([activityVersion]),
            _activityStructureService,
            registry);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        // Spec 258 R-3: read by the runtime when a fault passes a composite that does not handle it.
        Assert.Equal(expected, executable.RootActivity.Metadata.GetValueOrDefault(RuntimeMetadataKeys.StructuralFaultHandling));
    }

    public static TheoryData<Type, string?> AcceptsRescheduledFaultedChildCases => new()
    {
        { typeof(RescheduledFaultedChildProbe), "true" },
        { typeof(ChildFaultHandlingProbe), null },
        { typeof(LegacyTriggerActivity), null }
    };

    [Theory]
    [MemberData(nameof(AcceptsRescheduledFaultedChildCases))]
    public async Task The_node_says_it_accepts_a_rescheduled_faulted_child_only_when_its_type_opts_in(Type activityType, string? expected)
    {
        var activityVersion = LegacyTriggerActivityVersion(activityType);
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(activityType, TypeAliasConvention.CanonicalAlias(activityType));
        var compiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(new ActivityNode("node", activityVersion.Id, [], []))),
            new FakeActivityVersionStore([activityVersion]),
            _activityStructureService,
            registry);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        // #3135: read by the RescheduleActivity preflight for a faulted child this node already evaluated.
        Assert.Equal(expected, executable.RootActivity.Metadata.GetValueOrDefault(RuntimeMetadataKeys.AcceptsRescheduledFaultedChild));
    }

    private sealed class RescheduledFaultedChildProbe : IActivityResult<ActivityUnit>, IRuntimeActivityChildCompletionHandler, IRuntimeAcceptsRescheduledFaultedChild
    {
        public ValueTask<RuntimeStructuralContinuation> OnChildCompletedAsync(ActivityChildCompletedContext context) =>
            ValueTask.FromResult(RuntimeStructuralContinuation.Complete());
    }

    public static TheoryData<Type, LostUpdateMode, string?> LostUpdateModeCases => new()
    {
        { typeof(LegacyTriggerActivity), LostUpdateMode.Default, null },
        { typeof(LegacyTriggerActivity), LostUpdateMode.Fault, RuntimeMetadataKeys.LostUpdateModeFault },
        { typeof(StrictLostUpdateProbe), LostUpdateMode.Default, RuntimeMetadataKeys.LostUpdateModeFault },
        { typeof(StrictLostUpdateProbe), LostUpdateMode.Fault, RuntimeMetadataKeys.LostUpdateModeFault }
    };

    // Spec 1221 FR-012 (T022): strict read-modify-write is pinned when the activity type declares it or the node's setting
    // (set through the design API) asks for it; a node setting never downgrades a type's declaration, and the default
    // mode leaves no key.
    [Theory]
    [MemberData(nameof(LostUpdateModeCases))]
    public async Task The_node_pins_the_Fault_lost_update_mode_from_its_type_or_its_own_setting(Type activityType, LostUpdateMode nodeMode, string? expected)
    {
        var activityVersion = LegacyTriggerActivityVersion(activityType);
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(activityType, TypeAliasConvention.CanonicalAlias(activityType));
        var compiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(new ActivityNode("node", activityVersion.Id, [], []) { LostUpdateMode = nodeMode })),
            new FakeActivityVersionStore([activityVersion]),
            _activityStructureService,
            registry);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal(expected, executable.RootActivity.Metadata.GetValueOrDefault(RuntimeMetadataKeys.LostUpdateMode));
    }

    // Spec 1221 FR-019 (T030): the node's opt-out of the background admission refresh is pinned on the node; refresh on
    // (the default) leaves no key.
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, RuntimeMetadataKeys.BackgroundInputRefreshOff)]
    public async Task The_node_pins_its_background_input_refresh_opt_out(bool disable, string? expected)
    {
        var activityVersion = LegacyTriggerActivityVersion(typeof(LegacyTriggerActivity));
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(typeof(LegacyTriggerActivity), TypeAliasConvention.CanonicalAlias(typeof(LegacyTriggerActivity)));
        var compiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(new ActivityNode("node", activityVersion.Id, [], []) { DisableBackgroundInputRefresh = disable })),
            new FakeActivityVersionStore([activityVersion]),
            _activityStructureService,
            registry);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal(expected, executable.RootActivity.Metadata.GetValueOrDefault(RuntimeMetadataKeys.BackgroundInputRefresh));
    }

    [ActivityLostUpdateMode(LostUpdateMode.Fault)]
    private sealed class StrictLostUpdateProbe : IActivityResult<ActivityUnit>;

    // Spec 1231 FR-022, FR-024, FR-026 (T017, T019, T020): a VariableReference<T> input pins the variable it names, never a
    // value; the node's may-write set and the free-name marker are pinned on the published node and its contract.
    [Fact]
    public async Task A_bound_variable_reference_pins_its_target_and_the_may_write_set()
    {
        var compiler = VariableReferenceCompiler(typeof(VariableWriterProbe), bound: true);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var node = executable.RootActivity;
        var binding = node.InputBindings["Balance"];
        Assert.Equal(RuntimeInputBindingSource.Literal, binding.Source);
        Assert.Equal(VariableReferenceTypes.Alias, binding.TargetType.Alias);
        Assert.Equal("workflow", binding.LiteralValue!.Value.GetProperty("scopeId").GetString());
        Assert.Equal("balance", binding.LiteralValue.Value.GetProperty("variableKey").GetString());
        var input = node.ActivityContract!.Inputs["Balance"];
        Assert.Equal(ActivityVariableAccess.ReadWrite, input.VariableReference!.Access);
        Assert.Equal("Decimal", input.VariableReference.ValueType.Alias);
        Assert.Contains("\"variableKey\":\"balance\"", node.Metadata[RuntimeMetadataKeys.MayWriteVariables], StringComparison.Ordinal);
        Assert.False(node.Metadata.ContainsKey(RuntimeMetadataKeys.MayWriteEveryVisibleVariable));
        Assert.False(node.ActivityContract.AccessesUndeclaredVariables);
    }

    [Fact]
    public async Task An_unbound_variable_reference_is_refused_at_publish()
    {
        var compiler = VariableReferenceCompiler(typeof(VariableWriterProbe), bound: false);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("VF-VAR-001", failure.ToString(), StringComparison.Ordinal);
        Assert.Contains("'Balance'", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_marked_activity_pins_the_marker_on_its_contract_and_node()
    {
        var compiler = VariableReferenceCompiler(typeof(MarkedVariableWriterProbe), bound: true);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.True(executable.RootActivity.ActivityContract!.AccessesUndeclaredVariables);
        Assert.Equal("true", executable.RootActivity.Metadata[RuntimeMetadataKeys.MayWriteEveryVisibleVariable]);
    }

    private Elsa.Workflows.Publishing.Services.WorkflowExecutableCompiler VariableReferenceCompiler(Type activityType, bool bound)
    {
        var activityVersion = LegacyTriggerActivityVersion(activityType);
        activityVersion.Inputs =
        [
            new InputDefinition("Balance", "Balance", new TypeReference("Decimal"), null, "Balance", null, IsNullable: false,
                IsRequired: true, UiHint: InputVariableAccess.UiHint, DefaultSyntax: InputVariableAccess.ExpressionType,
                VariableAccess: InputVariableAccess.ReadWrite)
        ];
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(activityType, TypeAliasConvention.CanonicalAlias(activityType));
        ArgumentState[] inputs = bound
            ?
            [
                new ArgumentState("Balance",
                    new Elsa.Expressions.Core.Models.ArgumentValue(JsonSerializer.SerializeToElement(new { referenceKey = "balance", declaringScopeId = "workflow" }), "Variable"),
                    null, null, null, null)
            ]
            : [];
        return TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(
                new ActivityNode("node", activityVersion.Id, inputs, []),
                variables: [new Elsa.Expressions.Core.Models.VariableDefinition("balance", "balance", new TypeReference("Decimal"), null, null)])),
            new FakeActivityVersionStore([activityVersion]),
            _activityStructureService,
            registry);
    }

    private sealed class VariableWriterProbe : IActivityResult<ActivityUnit>;

    [AccessesUndeclaredVariables]
    private sealed class MarkedVariableWriterProbe : IActivityResult<ActivityUnit>;

    // An engine script activity resolves names itself, so it is pinned exactly as the marker is.
    [Fact]
    public async Task An_engine_consumer_activity_is_pinned_as_writing_every_visible_variable()
    {
        var compiler = VariableReferenceCompiler(typeof(EngineConsumerProbe), bound: true);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.True(executable.RootActivity.ActivityContract!.AccessesUndeclaredVariables);
        Assert.Equal("true", executable.RootActivity.Metadata[RuntimeMetadataKeys.MayWriteEveryVisibleVariable]);
    }

    private sealed class EngineConsumerProbe : IActivityResult<ActivityUnit>, Elsa.Activities.Runtime.Core.Contracts.IStepVariableSessionConsumer;

    [Theory]
    [InlineData(typeof(ChildControlProbe), true)]
    [InlineData(typeof(ChildFaultHandlingProbe), false)]
    public async Task Child_control_protocol_is_compiled_only_from_an_explicit_structural_declaration(Type activityType, bool declared)
    {
        var activityVersion = LegacyTriggerActivityVersion(activityType);
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(activityType, TypeAliasConvention.CanonicalAlias(activityType));
        var compiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(new ActivityNode("node", activityVersion.Id, [], []))),
            new FakeActivityVersionStore([activityVersion]), _activityStructureService, registry);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal(declared ? "test.control" : null, executable.RootActivity.Metadata.GetValueOrDefault(RuntimeMetadataKeys.ChildControlConsumerKey));
        Assert.Equal(declared ? "1" : null, executable.RootActivity.Metadata.GetValueOrDefault(RuntimeMetadataKeys.ChildControlConsumerVersion));
    }

    [Fact]
    public async Task A_control_declaration_without_the_structural_consumer_marker_cannot_be_published()
    {
        var activityType = typeof(InvalidChildControlProbe);
        var activityVersion = LegacyTriggerActivityVersion(activityType);
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(activityType, TypeAliasConvention.CanonicalAlias(activityType));
        var compiler = TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(new ActivityNode("node", activityVersion.Id, [], []))),
            new FakeActivityVersionStore([activityVersion]), _activityStructureService, registry);

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(async () =>
            await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)));
        Assert.Contains("control", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [ActivityChildControlConsumer("test.control", 1)]
    private sealed class ChildControlProbe : IActivityResult<ActivityUnit>, IRuntimeStructuralActivity, IRuntimeActivityChildControlConsumer
    {
        public ChildControlProbe() => throw new InvalidOperationException("Publishing must not activate the declared consumer.");
        public ValueTask<RuntimeStructuralContinuation> OnChildControlAsync(RuntimeChildControlContext context) => throw new NotSupportedException();
        public ValueTask<RuntimeStructuralContinuation> ExecuteStructureAsync(IRuntimeActivityExecutionContext context) =>
            throw new NotSupportedException();
    }

    [ActivityChildControlConsumer("test.control", 1)]
    private sealed class InvalidChildControlProbe : IActivityResult<ActivityUnit>;

    private sealed class ChildFaultHandlingProbe : IActivityResult<ActivityUnit>, IRuntimeActivityChildFaultHandler
    {
        public ValueTask<RuntimeStructuralContinuation> OnChildFaultedAsync(ActivityChildFaultedContext context) =>
            ValueTask.FromResult(RuntimeStructuralContinuation.Defer);
    }

    private sealed class DescendantFaultHandlingProbe : IActivityResult<ActivityUnit>, IRuntimeActivityChildFaultHandler, IRuntimeActivityDescendantFaultHandler
    {
        public ValueTask<RuntimeStructuralContinuation> OnChildFaultedAsync(ActivityChildFaultedContext context) =>
            ValueTask.FromResult(RuntimeStructuralContinuation.Defer);

        public ValueTask<RuntimeStructuralContinuation> OnDescendantFaultedAsync(ActivityDescendantFaultedContext context) =>
            ValueTask.FromResult(RuntimeStructuralContinuation.Defer);
    }

    public static TheoryData<Type, string> FirstPartyClrTriggers => new()
    {
        { typeof(EventActivity), EventActivity.ActivityType },
        { typeof(TimerActivity), TimerActivity.ActivityType },
        { typeof(CronActivity), CronActivity.ActivityType },
        { typeof(HttpEndpoint), HttpEndpoint.ActivityType }
    };

    [Theory]
    [MemberData(nameof(FirstPartyClrTriggers))]
    public async Task LegacyFirstPartyClrTriggerCatalogRow_CompilesWithTriggerProjection(Type activityType, string declaredActivityType)
    {
        var activityVersion = LegacyTriggerActivityVersion(activityType);
        var workflowVersion = WorkflowVersion(new ActivityNode("legacy-trigger", activityVersion.Id, [], []));
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(activityType, TypeAliasConvention.CanonicalAlias(activityType));
        var compiler = TestCompiler.Create(
            new FakeVersionStore(workflowVersion),
            new FakeActivityVersionStore([activityVersion]),
            _activityStructureService,
            registry);

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal(declaredActivityType, executable.RootActivity.ActivityType);
        Assert.Equal("Trigger", executable.RootActivity.Metadata[TriggerNodeMetadata.ExecutionTypeKey]);
    }

    [Fact]
    public async Task CompilesJavaScriptBoundInputIntoRuntimeExpressionBinding()
    {
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var compiler = Compiler(WorkflowVersion(Node("write-js", JavaScriptText("\"Hello \" + \"World\""))));

        var executable = await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: now,
            PublishedAt: now,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-"));

        var binding = Assert.Contains("Text", (IReadOnlyDictionary<string, RuntimeInputBinding>)executable.RootActivity.InputBindings);
        Assert.Equal(RuntimeInputBindingSource.Expression, binding.Source);
        Assert.Null(binding.LiteralValue);
        var expression = binding.Expression;
        Assert.NotNull(expression);
        Assert.Equal("JavaScript", expression!.Language);
        Assert.Equal("\"Hello \" + \"World\"", expression.Expression);
        Assert.Equal("String", expression.ResultType?.Id);
        Assert.Equal("String", binding.TargetType.Alias);
        Assert.Equal("Text", binding.Metadata["referenceKey"]);
    }

    [Fact]
    public async Task CompilesVariableReferenceInputIntoRuntimeExpressionBinding()
    {
        // #206: a structured Variable reference input must compile into a runtime expression binding
        // whose language is "Variable" and whose expression text round-trips the reference (reference
        // key + declaring scope), so the runtime VariableExpressionHandler resolves it at execution time.
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var reference = JsonSerializer.SerializeToElement(new { referenceKey = "var-counter", declaringScopeId = "node-sequence" });
        var declaration = new Elsa.Expressions.Core.Models.VariableDefinition("var-counter", "Counter", new("String"), null, null);
        var compiler = Compiler(WorkflowVersion(SequenceNode("node-sequence", [Node("write-var", VariableText(reference))], [declaration])));

        var executable = await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: now,
            PublishedAt: now,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-"));

        var binding = Assert.Contains("Text", (IReadOnlyDictionary<string, RuntimeInputBinding>)executable.NodesById["write-var"].InputBindings);
        Assert.Equal(RuntimeInputBindingSource.VariableRead, binding.Source);
        Assert.Null(binding.LiteralValue);
        Assert.Equal("var-counter", binding.Variable?.VariableKey);
        Assert.Equal("node-sequence", binding.Variable?.DeclaringScopeId);
    }

    [Fact]
    public async Task CompilesBareVariableReferenceKeyInputIntoRuntimeExpressionBinding()
    {
        // A Variable input may carry just a bare reference key string (workflow-scope reference).
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var declaration = new Elsa.Expressions.Core.Models.VariableDefinition("var-counter", "Counter", new("String"), null, null);
        var compiler = Compiler(WorkflowVersion(Node("write-var", VariableText(JsonSerializer.SerializeToElement("var-counter"))), variables: [declaration]));

        var executable = await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: now,
            PublishedAt: now,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-"));

        var binding = Assert.Contains("Text", (IReadOnlyDictionary<string, RuntimeInputBinding>)executable.RootActivity.InputBindings);
        Assert.Equal(RuntimeInputBindingSource.VariableRead, binding.Source);
        Assert.Equal("var-counter", binding.Variable?.VariableKey);
        Assert.Equal(Elsa.Expressions.Core.Models.VariableReference.WorkflowScopeId, binding.Variable?.DeclaringScopeId);
    }

    [Fact]
    public async Task CompilingVariableInputWithoutReferenceKeyThrows()
    {
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var compiler = Compiler(WorkflowVersion(Node("write-var", VariableText(JsonSerializer.SerializeToElement(new { declaringScopeId = "node-sequence" })))));

        await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: now,
            PublishedAt: now,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-")).AsTask());
    }

    [Fact]
    public async Task CompilingUnknownVersionIdThrowsTypedCompilationException()
    {
        // #397: version-source resolution used to run before the try block, so a store lookup failure for an
        // unknown VersionId escaped as a raw ArgumentException that the publish path could not distinguish from
        // a real compilation error. Resolution now runs inside the guarded region, so the failure surfaces as a
        // typed WorkflowExecutableCompilationException (DefinitionId/VersionId unknown because resolution failed).
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var compiler = Compiler(WorkflowVersion(Node("write-one", Text("hello"))));

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "missing-version",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: now,
            PublishedAt: now,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-")).AsTask());

        Assert.Null(exception.DefinitionId);
        Assert.Null(exception.DefinitionVersionId);
        Assert.Contains("missing-version", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompilingExpressionInputWithoutExpressionTextThrows()
    {
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var compiler = Compiler(WorkflowVersion(Node("write-js", JavaScriptText(""))));

        await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: now,
            PublishedAt: now,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-")).AsTask());
    }

    [Fact]
    public async Task CompilesBoundTextInputIntoRuntimeLiteralBinding()
    {
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var compiler = Compiler(WorkflowVersion(Node("write-hello", Text("Hello World!"))));

        var executable = await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: now,
            PublishedAt: now,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-"));

        var binding = Assert.Contains("Text", (IReadOnlyDictionary<string, RuntimeInputBinding>)executable.RootActivity.InputBindings);
        Assert.Equal(RuntimeInputBindingSource.Literal, binding.Source);
        Assert.Equal("Text", binding.InputName);
        Assert.Equal("Hello World!", binding.LiteralValue?.GetString());
        Assert.Equal("Text", binding.Metadata["referenceKey"]);
        Assert.Equal("String", binding.TargetType.Alias);
    }

    [Fact]
    public async Task CompiledObjectCollectionInputPreservesTheAuthoredArray()
    {
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var compiler = Compiler(WorkflowVersion(WriteLinesNode("write-lines", ObjectLines(["Hello", "World"]))));

        var executable = await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: now,
            PublishedAt: now,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-"));

        var binding = Assert.Contains("Lines", (IReadOnlyDictionary<string, RuntimeInputBinding>)executable.RootActivity.InputBindings);
        Assert.Equal(RuntimeInputBindingSource.Literal, binding.Source);
        Assert.Equal(JsonValueKind.Array, binding.LiteralValue?.ValueKind);

        Assert.Equal(new[] { "Hello", "World" }, binding.LiteralValue!.Value.Deserialize<string[]>());
    }

    [Fact]
    public async Task CompilesTransientWorkflowExecutableWithExpirationAndMetadata()
    {
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var expiresAt = now.AddMinutes(30);
        var compiler = Compiler(WorkflowVersion(SequenceNode(
            "sequence",
            [
                Node("write-one", Text("one")),
                Node("write-two", Text("two"))
            ])));

        var executable = await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.TestRun,
            CreatedAt: now,
            PublishedAt: null,
            ExpiresAt: expiresAt,
            ArtifactIdPrefix: "test-artifact-",
            CompatibilityMetadata: new Dictionary<string, string> { ["runtime.testRunId"] = "testrun-1" }));

        // Scope/expiry are reference facts now; the compiled artifact is pure behavior. The compile
        // request still carries them (the publish/test-run handlers stamp them onto the reference), but the
        // executable itself only exposes behavior + compatibility metadata.
        Assert.StartsWith("test-artifact-", executable.Identity.ArtifactId, StringComparison.Ordinal);
        Assert.Equal("testrun-1", executable.CompatibilityMetadata["runtime.testRunId"]);
        Assert.Equal(3, executable.Nodes.Count);
    }

    [Fact]
    public async Task CompilesDraftSnapshotWithoutReadingDurableWorkflowVersion()
    {
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var compiler = TestCompiler.Create(
            new ThrowingVersionStore(),
            new FakeActivityVersionStore([_writeLineActivity]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create());

        var executable = await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "draft:snapshot-1",
            Scope: WorkflowExecutableReferenceScope.TestRun,
            CreatedAt: now,
            PublishedAt: null,
            ExpiresAt: now.AddMinutes(30),
            ArtifactIdPrefix: "test-artifact-")
        {
            Source = new WorkflowExecutableCompileSource(
                DefinitionId: "definition-1",
                DefinitionVersionId: "draft:snapshot-1",
                ArtifactVersion: "draft",
                State: new WorkflowDefinitionState([], Node("write-one", Text("hello")), [], [], null),
                SourceKind: "WorkflowDraftSnapshot",
                SourceId: "snapshot-1",
                SourceVersion: "draft")
        });

        Assert.StartsWith("test-artifact-", executable.Identity.ArtifactId, StringComparison.Ordinal);
        Assert.Equal("definition-1", executable.Identity.DefinitionId);
        Assert.Equal("draft:snapshot-1", executable.Identity.DefinitionVersionId);
    }

    [Fact]
    public async Task CompilesContainerScopedVariablesIntoExecutableStructure()
    {
        // Publishing/runtime materialization (#207): container-scoped variable declarations authored
        // on a Sequence must survive compilation into the executable structure so the runtime can
        // read them without re-reading the design document.
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var counter = new Elsa.Expressions.Core.Models.VariableDefinition(
            ReferenceKey: "var-counter",
            Name: "Counter",
            Type: new TypeReference("String"),
            StorageDriverType: null,
            Default: ArgumentValue.FromClr("0", "Literal"));
        var compiler = Compiler(WorkflowVersion(SequenceNode(
            "sequence",
            [Node("write-one", Text("one"))],
            [counter])));

        var executable = await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: now,
            PublishedAt: now,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-"));

        var structure = executable.RootActivity.Structure;
        Assert.NotNull(structure);
        var executableStructure = structure!.Payload.Deserialize<RuntimeVariableStructureProjection>(
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(executableStructure);
        var materializedVariable = Assert.Single(executableStructure!.Variables);
        Assert.Equal("var-counter", materializedVariable.VariableKey);
        Assert.Equal("Counter", materializedVariable.Name);
    }

    [Fact]
    public async Task CompilesWorkflowScopeVariablesOntoExecutableAndIntoBehavioralHash()
    {
        // #972: workflow-level state.Variables compile into WorkflowExecutable.WorkflowVariables — the
        // declarations that seed the runtime's root variable frame. They are behavioral content: declaring
        // a workflow variable is a distinct artifact identity, while a variable-less workflow hashes
        // byte-identically to before the field existed.
        var now = new DateTimeOffset(2026, 7, 22, 12, 0, 0, TimeSpan.Zero);
        var node = Node("write-one", Text("hello"));
        var message = new Elsa.Expressions.Core.Models.VariableDefinition(
            ReferenceKey: "var-message",
            Name: "Message",
            Type: new TypeReference("String"),
            StorageDriverType: null,
            Default: ArgumentValue.FromClr("hello", "Literal"));

        var without = await Compiler(WorkflowVersion(node)).CompileAsync(NewRequest(now));
        var with = await Compiler(WorkflowVersion(node, variables: [message])).CompileAsync(NewRequest(now));

        Assert.Empty(without.WorkflowVariables);
        var declaration = Assert.Single(with.WorkflowVariables);
        Assert.Equal("var-message", declaration.VariableKey);
        Assert.Equal("Message", declaration.Name);
        Assert.Equal("String", declaration.Type.Alias);
        Assert.Equal("hello", declaration.InitialBinding!.Literal!.InlineValue!.Value.GetString());
        Assert.NotEqual(without.Identity.ArtifactHash, with.Identity.ArtifactHash);
    }

    [Fact]
    public async Task BindsAssignmentCaptureToOnePublishedRootDeclaration()
    {
        var node = Node("write-one", Text("hello"));
        var variable = new Elsa.Expressions.Core.Models.VariableDefinition("balance", "Balance", new("Int32"), null, null);
        var selected = variable with { CaptureAssignments = true };
        var now = DateTimeOffset.UtcNow;

        var ordinary = await Compiler(WorkflowVersion(node, variables: [variable])).CompileAsync(NewRequest(now));
        var optedIn = await Compiler(WorkflowVersion(node, variables: [selected])).CompileAsync(NewRequest(now));
        Assert.False(Assert.Single(ordinary.WorkflowVariables).CaptureAssignments);
        Assert.True(Assert.Single(optedIn.WorkflowVariables).CaptureAssignments);
        Assert.NotEqual(ordinary.Identity.ArtifactHash, optedIn.Identity.ArtifactHash);

        var roundTrip = JsonSerializer.Deserialize<RuntimeVariableDeclaration>(JsonSerializer.Serialize(Assert.Single(optedIn.WorkflowVariables)));
        Assert.True(roundTrip!.CaptureAssignments);
        var old = JsonSerializer.Serialize(Assert.Single(ordinary.WorkflowVariables));
        Assert.DoesNotContain(nameof(RuntimeVariableDeclaration.CaptureAssignments), old, StringComparison.OrdinalIgnoreCase);
        Assert.False(JsonSerializer.Deserialize<RuntimeVariableDeclaration>(old)!.CaptureAssignments);

        var second = selected with { ReferenceKey = "other", Name = "Other" };
        var multiple = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            Compiler(WorkflowVersion(node, variables: [selected, second])).CompileAsync(NewRequest(now)).AsTask());
        Assert.Contains("one", multiple.Message, StringComparison.OrdinalIgnoreCase);

        var nested = SequenceNode("sequence", [node], [selected]);
        var local = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            Compiler(WorkflowVersion(nested)).CompileAsync(NewRequest(now)).AsTask());
        Assert.Contains("workflow-root", local.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Intrinsic_value_metadata_matches_actual_null_and_missing_input_admission()
    {
        var variable = new Elsa.Expressions.Core.Models.VariableDefinition("message", "Message", new("String"), null, null);
        var set = SetIntrinsicNode("set", "message");
        var version = WorkflowVersion(set, variables: [variable]);
        var authority = TestCompiler.SourceAuthority(new FakeActivityVersionStore([]), _activityStructureService);
        var analysis = await authority.AnalyzeAsync(new("WorkflowDefinition", "draft", "revision", set, [], [variable], []), new("set", "value"));
        Assert.NotNull(analysis.Target);
        Assert.True(analysis.Target.IsRequired);
        Assert.True(analysis.Target.IsNullable);
        Assert.Equal("String", analysis.Target.Type.Alias);
        Assert.Equal(WorkflowIntrinsicKind.Set, (await Compiler(version).CompileAsync(NewRequest(DateTimeOffset.UtcNow))).RootActivity.IntrinsicKind);

        var nullValue = set with { Inputs = [new WorkflowArgumentState("value", ArgumentValue.FromClr(null, "Literal"), null, null, null, null)] };
        var nullExecutable = await Compiler(WorkflowVersion(nullValue, variables: [variable])).CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        Assert.Equal(ValuePresence.ExplicitNull, nullExecutable.RootActivity.InputBindings["value"].Literal!.Presence);
        var missingFailure = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            Compiler(WorkflowVersion(set with { Inputs = [] }, variables: [variable])).CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());
        Assert.Contains("requires exactly these inputs", missingFailure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Set_intrinsic_targeting_an_invisible_variable_fails_publication()
    {
        // #972 publish backstop (PR #971 two-guard pattern): a Set whose target is declared in no
        // reachable scope is refused at publication instead of poisoning at runtime.
        var compiler = Compiler(WorkflowVersion(SequenceNode(
            "sequence",
            [SetIntrinsicNode("set-1", "var-missing")])));

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("var-missing", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not visible", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Json_storage_variables_compile_as_inline_workflow_state_including_defaults()
    {
        var variable = new Elsa.Expressions.Core.Models.VariableDefinition("message", "Message", new TypeReference("String"), "elsa.json", ArgumentValue.FromClr("hello", "Literal"));
        var executable = await Compiler(WorkflowVersion(Node("write-one", Text("hello")), variables: [variable]))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var declaration = Assert.Single(executable.WorkflowVariables);
        Assert.Equal(DurableValueStorage.Inline, declaration.Policy.Storage);
        Assert.Equal(DurableValueStorage.Inline, declaration.InitialBinding!.EffectivePolicy.Storage);
        Assert.Equal("hello", declaration.InitialBinding.Literal!.InlineValue!.Value.GetString());
    }

    [Fact]
    public async Task Set_intrinsic_targeting_a_declared_workflow_variable_compiles()
    {
        var message = new Elsa.Expressions.Core.Models.VariableDefinition(
            ReferenceKey: "var-message",
            Name: "Message",
            Type: new TypeReference("String"),
            StorageDriverType: null,
            Default: null);
        var compiler = Compiler(WorkflowVersion(
            SequenceNode("sequence", [SetIntrinsicNode("set-1", "var-message")]),
            variables: [message]));

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var setNode = executable.NodesById["set-1"];
        Assert.Equal(WorkflowIntrinsicKind.Set, setNode.IntrinsicKind);
        Assert.Equal("var-message", setNode.IntrinsicVariable?.VariableKey);
    }

    [Fact]
    public async Task Set_intrinsic_with_an_empty_scope_targets_the_workflow_variable()
    {
        var message = new Elsa.Expressions.Core.Models.VariableDefinition(
            ReferenceKey: "var-message",
            Name: "Message",
            Type: new TypeReference("String"),
            StorageDriverType: null,
            Default: null);
        var compiler = Compiler(WorkflowVersion(
            SequenceNode("sequence", [SetIntrinsicNode("set-1", "var-message", declaringScopeId: "")]),
            variables: [message]));

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal(
            Elsa.Expressions.Core.Models.VariableReference.WorkflowScopeId,
            executable.NodesById["set-1"].IntrinsicVariable?.DeclaringScopeId);
    }

    [Theory]
    [InlineData("Literal", "Any")]
    [InlineData("JavaScript", "Any")]
    [InlineData("Variable", "Any")]
    [InlineData("Literal", "Int64")]
    public async Task Set_compiles_against_the_selected_variable_declaration(string syntax, string authoredAlias)
    {
        var counter = new Elsa.Expressions.Core.Models.VariableDefinition(
            "counter", "Counter", new TypeReference("Int32"), null, ArgumentValue.FromClr(0, "Literal"));
        object value = syntax switch
        {
            "JavaScript" => "getVariable('Counter') + 1",
            "Variable" => "counter",
            _ => 7
        };
        var set = DynamicSetIntrinsicNode("set-counter", "counter", value, syntax, authoredAlias: authoredAlias);
        var compiler = Compiler(WorkflowVersion(SequenceNode("root", [set]), variables: [counter]));

        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var binding = executable.NodesById["set-counter"].InputBindings[WorkflowIntrinsicInputKeys.Value];
        Assert.Equal("Int32", binding.TargetType.Alias);
        if (syntax == "Literal")
            Assert.Equal(7, binding.Literal!.InlineValue!.Value.GetInt32());
        if (syntax == "JavaScript")
            Assert.Equal("Int32", binding.Expression!.ResultType!.Id);
    }

    [Theory]
    [InlineData("workflow", "Int32")]
    [InlineData("container", "Boolean")]
    public async Task Set_resolves_its_declaring_scope_when_variable_keys_and_names_are_shadowed(string scope, string expectedAlias)
    {
        var workflowCounter = new Elsa.Expressions.Core.Models.VariableDefinition("counter", "Counter", new TypeReference("Int32"), null, null);
        var localCounter = workflowCounter with { Type = new TypeReference("Boolean") };
        var set = DynamicSetIntrinsicNode("set-counter", "counter", "true", "JavaScript", scope);
        var root = SequenceNode("container", [set], [localCounter]);

        var executable = await Compiler(WorkflowVersion(root, variables: [workflowCounter]))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var binding = executable.NodesById["set-counter"].InputBindings[WorkflowIntrinsicInputKeys.Value];
        Assert.Equal(expectedAlias, binding.TargetType.Alias);
        Assert.Equal(scope, executable.NodesById["set-counter"].IntrinsicVariable!.DeclaringScopeId);
    }

    [Fact]
    public async Task Set_uses_the_selected_variables_collection_shape()
    {
        var numbers = new Elsa.Expressions.Core.Models.VariableDefinition("numbers", "Numbers", new TypeReference("Int32", CollectionKind.Array), null, null);
        var set = DynamicSetIntrinsicNode("set-numbers", "numbers", new[] { 1, 2 }, "Literal");

        var executable = await Compiler(WorkflowVersion(SequenceNode("root", [set]), variables: [numbers]))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var binding = executable.NodesById["set-numbers"].InputBindings[WorkflowIntrinsicInputKeys.Value];
        Assert.Equal(CollectionKind.Array, binding.TargetType.CollectionKind);
        Assert.Equal(new[] { 1, 2 }, binding.Literal!.InlineValue!.Value.EnumerateArray().Select(item => item.GetInt32()));
    }

    [Fact]
    public async Task Set_refuses_an_invalid_literal_at_publication_instead_of_publishing_a_poisoned_assignment()
    {
        var counter = new Elsa.Expressions.Core.Models.VariableDefinition("counter", "Counter", new TypeReference("Int32"), null, null);
        var set = DynamicSetIntrinsicNode("set-counter", "counter", "not a number", "Literal");
        var compiler = Compiler(WorkflowVersion(SequenceNode("root", [set]), variables: [counter]));

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("set-counter", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Int32", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Variable")]
    [InlineData("WorkflowRequest")]
    public async Task Set_refuses_a_statically_incompatible_source_contract(string syntax)
    {
        var counter = new Elsa.Expressions.Core.Models.VariableDefinition("counter", "Counter", new TypeReference("Int32"), null, null);
        var source = counter with { ReferenceKey = "source", Name = "Source", Type = new TypeReference("String") };
        object reference = syntax == "Variable" ? "source" : new { memberKey = "source" };
        var set = DynamicSetIntrinsicNode("set-counter", "counter", reference, syntax);
        var compiler = Compiler(WorkflowVersion(SequenceNode("root", [set]),
            inputs: [WorkflowInput("source", new TypeReference("String"), true)], variables: [counter, source]));

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("set-counter", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Int32", exception.Message, StringComparison.Ordinal);
        Assert.Contains("String", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Variable")]
    [InlineData("WorkflowRequest")]
    public async Task Set_pins_safe_numeric_widening_from_a_referenced_source(string syntax)
    {
        var counter = new Elsa.Expressions.Core.Models.VariableDefinition("counter", "Counter", new TypeReference("Int64"), null, null);
        var source = counter with { ReferenceKey = "source", Name = "Source", Type = new TypeReference("Int32") };
        object reference = syntax == "Variable" ? "source" : new { memberKey = "source" };
        var set = DynamicSetIntrinsicNode("set-counter", "counter", reference, syntax);

        var executable = await Compiler(WorkflowVersion(SequenceNode("root", [set]),
            inputs: [WorkflowInput("source", new TypeReference("Int32"), true)], variables: [counter, source]))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var plan = executable.NodesById["set-counter"].InputBindings[WorkflowIntrinsicInputKeys.Value].ConversionPlan;
        Assert.NotNull(plan);
        Assert.Equal("Int32", plan.SourceType.Alias);
        Assert.Equal("Int64", plan.TargetType.Alias);
        Assert.Equal(ValueConversionOperation.NumericWidening, plan.Operation);
    }

    // Object and Elsa.Any read as Any, the dynamic kind: no static source contract (spec 1228 FR-018).
    [Theory]
    [InlineData("Any")]
    [InlineData("Elsa.Any")]
    [InlineData("Object")]
    public async Task Set_defers_projected_request_type_validation_to_runtime(string sourceAlias)
    {
        var counter = new Elsa.Expressions.Core.Models.VariableDefinition("counter", "Counter", new TypeReference("Int32"), null, null);
        var set = DynamicSetIntrinsicNode("set-counter", "counter", new { memberKey = "source", path = "count" }, "WorkflowRequest");
        var executable = await Compiler(WorkflowVersion(SequenceNode("root", [set]),
            inputs: [WorkflowInput("source", new TypeReference(sourceAlias), true)], variables: [counter]))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var plan = executable.NodesById["set-counter"].InputBindings[WorkflowIntrinsicInputKeys.Value].ConversionPlan;
        Assert.Null(plan);
        Assert.Equal("Int32", executable.NodesById["set-counter"].InputBindings[WorkflowIntrinsicInputKeys.Value].TargetType.Alias);
    }

    [Theory]
    [InlineData("Guid")]
    [InlineData("DateTime")]
    [InlineData("TimeSpan")]
    public async Task Set_preserves_matching_request_contracts_for_registered_non_numeric_types(string alias)
    {
        var initialJson = alias switch { "Guid" => "\"cb9ac5e1-dff7-4cdd-9ba7-bbe07fa64aa1\"", "DateTime" => "\"2026-11-23T00:00:00Z\"", _ => "\"00:00:01\"" };
        var target = new Elsa.Expressions.Core.Models.VariableDefinition("target", "Target", new TypeReference(alias), null,
            new ArgumentValue(JsonSerializer.Deserialize<JsonElement>(initialJson), "Literal"));
        var set = DynamicSetIntrinsicNode("set-target", "target", new { memberKey = "source" }, "WorkflowRequest");
        var executable = await Compiler(WorkflowVersion(SequenceNode("root", [set]),
            inputs: [WorkflowInput("source", new TypeReference(alias), true)], variables: [target]))
            .CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var plan = executable.NodesById["set-target"].InputBindings[WorkflowIntrinsicInputKeys.Value].ConversionPlan;
        Assert.NotNull(plan);
        Assert.Equal(ValueConversionOperation.Identity, plan.Operation);
        Assert.Equal(alias, plan.TargetType.Alias);
    }

    private static ActivityNode DynamicSetIntrinsicNode(
        string nodeId,
        string variableKey,
        object value,
        string syntax,
        string scope = "workflow",
        string authoredAlias = "Any") =>
        new(nodeId, "elsa.intrinsic.set@1",
            [new WorkflowArgumentState(WorkflowIntrinsicInputKeys.Value, ArgumentValue.FromClr(JsonSerializer.SerializeToElement(value), syntax), null, null, null, null)], [])
        {
            Intrinsic = new AuthoredWorkflowIntrinsic(AuthoredWorkflowIntrinsicKind.Set,
                new TypeReference(authoredAlias), new Elsa.Expressions.Core.Models.VariableReference(variableKey, scope))
        };

    private static ActivityNode SetIntrinsicNode(
        string nodeId,
        string variableKey,
        string? declaringScopeId = Elsa.Expressions.Core.Models.VariableReference.WorkflowScopeId) =>
        new(
            nodeId,
            "$intrinsic",
            [new WorkflowArgumentState(
                WorkflowIntrinsicInputKeys.Value,
                ArgumentValue.FromClr(JsonSerializer.SerializeToElement("hello"), "Literal"),
                null, null, null, null)],
            [])
        {
            Intrinsic = new AuthoredWorkflowIntrinsic(
                AuthoredWorkflowIntrinsicKind.Set,
                new TypeReference("String"),
                new Elsa.Expressions.Core.Models.VariableReference(variableKey, declaringScopeId))
        };

    [Fact]
    public async Task Duplicate_workflow_variable_reference_key_fails_publication()
    {
        var duplicate = new Elsa.Expressions.Core.Models.VariableDefinition(
            ReferenceKey: "var-message",
            Name: "Message",
            Type: new TypeReference("String"),
            StorageDriverType: null,
            Default: null);
        var compiler = Compiler(WorkflowVersion(Node("write-one", Text("hello")), variables: [duplicate, duplicate with { Name = "Other" }]));

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("var-message", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IndexesResumeTargetHandlerIntoExecutable()
    {
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var compiler = ResumeCompiler(WorkflowVersion(ResumeNode("delay-1")), _resumeProbeActivity);

        var executable = await compiler.CompileAsync(NewRequest(now));

        var resumeTarget = Assert.Contains(
            "delay-1:resume-target:probe",
            (IReadOnlyDictionary<string, WorkflowExecutableResumeTarget>)executable.ResumeTargets);
        Assert.Equal("delay-1", resumeTarget.ExecutableNodeId);
        Assert.Equal("resume-target:probe", resumeTarget.LocalResumeTargetId);
        Assert.Equal(nameof(ResumeProbeActivity.OnResumeAsync), resumeTarget.HandlerKey);
    }

    [Theory]
    [InlineData(typeof(Delay), "Elsa.Delay", nameof(Delay.Duration), "00:00:02", "resume-target:durable-timer")]
    [InlineData(typeof(EventActivity), EventActivity.ActivityType, nameof(EventActivity.EventName), "ready", EventActivity.ResumeTargetId)]
    public async Task Installed_waits_preserve_the_compiled_resume_target_without_a_runtime_alias(
        Type activity, string key, string inputKey, string value, string localTarget)
    {
        var services = new ServiceCollection().AddLogging();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        new KernelActivitiesSchedulingFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var provider = scope.ServiceProvider;
        var registry = provider.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var registration = Assert.Single(registry.All, item => item.Descriptor.Type == key);
        Assert.Same(activity, registration.ImplementationType);
        Assert.DoesNotContain(provider.GetServices<RuntimeActivityRegistration>(), item => item.ActivityType == activity);

        var fixture = SecretBindingCompilerFixture.ClrActivityVersion(activity);
        var version = registration.Descriptor.Version;
        var inputs = new[] { new WorkflowArgumentState(inputKey, ArgumentValue.FromClr(value, "Literal"), null, null, null, null) };
        var authored = new ActivityNode("wait", fixture.Id, inputs, []);
        var legacyAlias = TestWellKnownTypeRegistry.Create();
        legacyAlias.RegisterType(activity, key);
        var noAlias = TestWellKnownTypeRegistry.Create();
        Assert.False(noAlias.TryGetType(key, out _));

        var withAlias = await Compile(legacyAlias, version, key);
        var installed = await Compile(noAlias, version, key);

        var expected = Assert.Single(withAlias.ResumeTargets).Value;
        Assert.Equal(("wait", localTarget, "ResumeAsync"), (expected.ExecutableNodeId, expected.LocalResumeTargetId, expected.HandlerKey));
        var target = Assert.Single(installed.ResumeTargets).Value;
        Assert.Equal(("wait", localTarget, "ResumeAsync"), (target.ExecutableNodeId, target.LocalResumeTargetId, target.HandlerKey));
        Assert.Equal((key, version), (installed.RootActivity.ActivityType, installed.RootActivity.ActivityTypeVersion));
        Assert.Equal(withAlias.Identity.ArtifactHash, installed.Identity.ArtifactHash);

        var historical = Assert.Single((await Compile(noAlias, version, activity.FullName!)).ResumeTargets).Value;
        Assert.Equal((target.ExecutableNodeId, target.LocalResumeTargetId, target.HandlerKey),
            (historical.ExecutableNodeId, historical.LocalResumeTargetId, historical.HandlerKey));

        Assert.Empty((await Compile(legacyAlias, "999.0.0", key)).ResumeTargets);
        const string foreignAlias = "Tests.OtherResumeTarget";
        legacyAlias.RegisterType(typeof(ResumeProbeActivity), foreignAlias);
        Assert.Empty((await Compile(legacyAlias, version, foreignAlias)).ResumeTargets);

        Task<WorkflowExecutable> Compile(IWellKnownTypeRegistry aliases, string pin, string descriptorAlias)
        {
            var catalogRow = new ActivityDefinitionVersion(pin, fixture.DefinitionId)
            {
                Id = fixture.Id,
                Definition = new ActivityDefinition { Id = fixture.DefinitionId, ActivityTypeKey = key, Category = "Test" },
                ProviderKey = fixture.ProviderKey,
                ProviderSchemaVersion = fixture.ProviderSchemaVersion,
                ConsumerKey = fixture.ConsumerKey,
                ConsumerSchemaVersion = fixture.ConsumerSchemaVersion,
                DescriptorPayload = JsonConversionContract.SerializeToElement(new ClrActivityDescriptor(descriptorAlias)),
                Inputs = fixture.Inputs
            };
            return TestCompiler.Create(new FakeVersionStore(WorkflowVersion(authored)), new FakeActivityVersionStore([catalogRow]),
                    _activityStructureService, aliases, installedRegistry: registry)
                .CompileAsync(NewRequest(DateTimeOffset.UnixEpoch)).AsTask();
        }
    }

    [Fact]
    public async Task ActivitiesWithoutResumeTargetsProduceEmptyResumeTargetMap()
    {
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var compiler = Compiler(WorkflowVersion(Node("write-one", Text("hello"))));

        var executable = await compiler.CompileAsync(NewRequest(now));

        Assert.Empty(executable.ResumeTargets);
    }

    [Fact]
    public async Task MultipleInstancesOfAResumeTargetActivityCompileToNodeScopedTargets()
    {
        var now = new DateTimeOffset(2026, 6, 24, 12, 0, 0, TimeSpan.Zero);
        var compiler = ResumeCompiler(
            WorkflowVersion(SequenceNode("seq", [ResumeNode("delay-1"), ResumeNode("delay-2")])),
            _resumeProbeActivity,
            _sequenceActivity);

        var executable = await compiler.CompileAsync(NewRequest(now));

        Assert.Equal(2, executable.ResumeTargets.Count);
        foreach (var nodeId in new[] { "delay-1", "delay-2" })
        {
            var target = Assert.Contains(
                $"{nodeId}:resume-target:probe",
                (IReadOnlyDictionary<string, WorkflowExecutableResumeTarget>)executable.ResumeTargets);
            Assert.Equal(nodeId, target.ExecutableNodeId);
            Assert.Equal("resume-target:probe", target.LocalResumeTargetId);
        }
    }

    private sealed class PassThroughRootWriteLeaseManager : IWorkflowExecutableRootWriteLeaseManager
    {
        public static PassThroughRootWriteLeaseManager Instance { get; } = new();

        public ValueTask ExecuteAsync(
            string artifactId,
            string leaseId,
            Func<CancellationToken, ValueTask> write,
            CancellationToken cancellationToken = default) =>
            write(cancellationToken);
    }

    private sealed class OpaqueOutputStorageDriver : IRuntimeDurableValueStorageDriver
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
        private int _next;
        public string DriverKey => "test.opaque.external";

        public ValueTask<RuntimeDurableValueEncoding> EncodeAsync(
            object? value,
            RuntimeValueTypeDescriptor type,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var locator = $"opaque-{Interlocked.Increment(ref _next)}";
            _values.Add(locator, value);
            return ValueTask.FromResult(new RuntimeDurableValueEncoding(
                DurableValueStorage.External,
                null,
                new DurableValueExternalReference(DriverKey, locator, new Dictionary<string, string>())));
        }

        public ValueTask<object?> DecodeAsync(DurableValueState state, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!StringComparer.Ordinal.Equals(state.Type.Id, DriverKey) ||
                state.ExternalReference is not { } reference ||
                !_values.TryGetValue(reference.Locator, out var value))
            {
                throw new InvalidOperationException($"Durable value '{state.DurableValueId}' is not encoded by '{DriverKey}'.");
            }
            return ValueTask.FromResult(value);
        }
    }

    private static WorkflowExecutableCompileRequest NewRequest(DateTimeOffset now) =>
        new(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: now,
            PublishedAt: now,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-");

    private async Task<WorkflowExecutable> CompileWithDependenciesAsync(
        WorkflowDefinitionVersion workflow,
        IReadOnlyCollection<ExecutableDependencyClaim> dependencies)
    {
        var compiler = TestCompiler.Create(
            new FakeVersionStore(workflow),
            new FakeActivityVersionStore([_writeLineActivity, _writeLinesActivity, _sequenceActivity, _legacyTriggerActivity]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create(),
            metadataEnricher: MetadataEnricher(new FixedDependencySource(dependencies)));

        return await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));
    }

    private WorkflowExecutableCompiler ValidatedDependencyCompiler(
        WorkflowDefinitionVersion workflow,
        IReadOnlyCollection<ExecutableDependencyClaim> dependencies,
        IWorkflowExecutableStore executableStore)
    {
        var publications = new EmptyActivityPublicationStore();
        var templates = new EmptyActivityTemplateReader();
        var references = new EmptySourceReferenceReader();
        var registry = TestWellKnownTypeRegistry.Create();
        var inputCompiler = new RuntimeInputBindingCompiler(registry);
        var outputCompiler = new RuntimeOutputCaptureCompiler(new RuntimeDurableValueStorageDriverRegistry(
            [new JsonRuntimeDurableValueStorageDriver()]));
        return new WorkflowExecutableCompiler(
            TestCompiler.SourceAuthority(
                new FakeActivityVersionStore([_writeLineActivity, _writeLinesActivity, _sequenceActivity, _legacyTriggerActivity]),
                _activityStructureService),
            new FakeVersionStore(workflow),
            new FakeActivityVersionStore([_writeLineActivity, _writeLinesActivity, _sequenceActivity, _legacyTriggerActivity]),
            publications,
            templates,
            references,
            new ActivityTemplatePlacer(
                publications,
                templates,
                references,
                new Sha256ActivityPlacementHasher(),
                _activityStructureService,
                inputCompiler,
                outputCompiler),
            inputCompiler,
            outputCompiler,
            new WorkflowExecutableHasher(),
            new ActivityTreeProjector(_activityStructureService),
            new ExecutableNodeCompiler(
                _activityStructureService,
                registry,
                inputCompiler,
                outputCompiler),
            placementSidecars: null,
            metadataEnricher: MetadataEnricher(new FixedDependencySource(dependencies)),
            executableStore: executableStore);
    }

    private WorkflowExecutable StoredExecutable(
        WorkflowExecutableIdentity identity,
        params WorkflowExecutableDependency[] dependencies) =>
        TestExecutable.Create(identity, dependencies);

    private static WorkflowExecutableIdentity StoredIdentity(
        string artifactId,
        string artifactHash,
        string definitionId = "definition-child",
        string definitionVersionId = "version-child") =>
        TestExecutable.Identity(artifactId, artifactHash, definitionId, definitionVersionId);

    private WorkflowExecutableCompiler ResumeCompiler(WorkflowDefinitionVersion workflowVersion, params ActivityDefinitionVersion[] activities)
    {
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(typeof(ResumeProbeActivity), typeof(ResumeProbeActivity).FullName!);
        registry.RegisterType(typeof(SequenceActivity), typeof(SequenceActivity).FullName!);

        return TestCompiler.Create(
            new FakeVersionStore(workflowVersion),
            new FakeActivityVersionStore([.. activities]),
            _activityStructureService,
            registry);
    }

    private static ActivityNode ResumeNode(string nodeId) => new(nodeId, "activity-probe", Inputs: [], Outputs: []);

    private readonly ActivityDefinitionVersion _resumeProbeActivity = ActivityVersion("activity-probe", typeof(ResumeProbeActivity).FullName!);

    [BackgroundExecutionSafe]
    private sealed class BackgroundSafeOutcomeConsumer : Activity, IRuntimeActivityChildOutcomeHandler
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition<ActivityUnit>.Complete(ActivityUnit.Value));

        public ValueTask<RuntimeStructuralContinuation> OnChildOutcomeAsync(ActivityChildOutcomeContext context) =>
            ValueTask.FromResult(RuntimeStructuralContinuation.Defer);
    }

    [BackgroundExecutionSafe]
    private sealed class BackgroundSafeUnitActivity : Activity
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition<ActivityUnit>.Complete(ActivityUnit.Value));
    }

    [BackgroundExecutionSafe]
    private sealed class BackgroundSafeObjectActivity : Activity<object>
    {
        protected override ValueTask<ActivityTransition<object>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition<object>.Complete(new object()));
    }

    [BackgroundExecutionSafe]
    private sealed class BackgroundSafeScalarActivity : Activity<int>
    {
        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition<int>.Complete(42));
    }

    private sealed record BackgroundSafeResult([property: Output(Key = "value")] string Value);

    [BackgroundExecutionSafe]
    private sealed class BackgroundSafeResultActivity : Activity<BackgroundSafeResult>
    {
        protected override ValueTask<ActivityTransition<BackgroundSafeResult>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition<BackgroundSafeResult>.Complete(new BackgroundSafeResult("result")));
    }

    [BackgroundExecutionSafe]
    private sealed class BackgroundSafeDtoActivity : Activity<BackgroundSafeResult>
    {
        protected override ValueTask<ActivityTransition<BackgroundSafeResult>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition<BackgroundSafeResult>.Complete(new BackgroundSafeResult("result")));
    }

    [BackgroundExecutionSafe]
    private sealed class BackgroundSafeStreamActivity : Activity<System.IO.Stream>
    {
        protected override ValueTask<ActivityTransition<System.IO.Stream>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete<System.IO.Stream>(new System.IO.MemoryStream()));
    }

    // A minimal type carrying a [ResumeTarget] handler plus the typed-result marker the publish-time
    // contract gate requires of every resolvable CLR activity.
    private sealed class ResumeProbeActivity : IActivityResult<ActivityUnit>
    {
        [ResumeTarget("resume-target:probe")]
        public ValueTask OnResumeAsync() => ValueTask.CompletedTask;
    }

    private WorkflowExecutableCompiler Compiler(
        WorkflowDefinitionVersion workflowVersion,
        IIncidentStrategyCatalog? incidentStrategyCatalog = null,
        IExecutableNodeMetadataEnricher? metadataEnricher = null)
    {
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(typeof(LegacyTriggerActivity), TypeAliasConvention.CanonicalAlias(typeof(LegacyTriggerActivity)));
        return TestCompiler.Create(
            new FakeVersionStore(workflowVersion),
            new FakeActivityVersionStore([_writeLineActivity, _writeLinesActivity, _sequenceActivity, _legacyTriggerActivity]),
            _activityStructureService,
            registry,
            metadataEnricher: metadataEnricher,
            incidentStrategyCatalog: incidentStrategyCatalog);
    }

    private WorkflowExecutableCompiler CompilerWithPublication(
        ActivityNode root,
        ActivityDefinitionVersionPublication publication,
        params ActivityDefinitionVersion[] activityVersions) =>
        TestCompiler.Create(
            new FakeVersionStore(WorkflowVersion(root)),
            new FakeActivityVersionStore([.. activityVersions]),
            _activityStructureService,
            TestWellKnownTypeRegistry.Create(),
            new SinglePublicationStore(publication));

    private static WorkflowDefinitionVersion WorkflowVersion(
        ActivityNode? rootActivity,
        IReadOnlyCollection<InputDefinition>? inputs = null,
        IReadOnlyCollection<Elsa.Expressions.Core.Models.VariableDefinition>? variables = null,
        IncidentStrategyReference? incidentStrategy = null) =>
        new("definition-1", "1.0.0")
        {
            Id = "version-1",
            Definition = new WorkflowDefinition { Id = "definition-1", Name = "Demo" },
            State = new WorkflowDefinitionState(
                variables ?? [],
                rootActivity,
                inputs ?? [],
                [],
                incidentStrategy is null ? null : new WorkflowStrategyOptions { IncidentStrategy = incidentStrategy })
        };

    private sealed class TestIncidentStrategyCatalog(
        IReadOnlyCollection<IncidentStrategyDescriptor> descriptors,
        IncidentStrategyReference defaultStrategy) : IIncidentStrategyCatalog
    {
        private readonly IReadOnlyDictionary<IncidentStrategyReference, IncidentStrategyDescriptor> _descriptors =
            descriptors.ToDictionary(descriptor => descriptor.Reference);

        public IncidentStrategyReference DefaultStrategy { get; } = defaultStrategy;

        public IReadOnlyCollection<IncidentStrategyDescriptor> List() => descriptors;

        public bool TryGet(IncidentStrategyReference reference, out IncidentStrategyDescriptor descriptor) =>
            _descriptors.TryGetValue(reference, out descriptor!);
    }

    private static WorkflowDefinitionVersion WorkflowVersionWithPersistenceMode(
        ActivityNode? rootActivity,
        string? persistenceMode) =>
        new("definition-1", "1.0.0")
        {
            Id = "version-1",
            Definition = new WorkflowDefinition { Id = "definition-1", Name = "Demo" },
            State = new WorkflowDefinitionState(
                [],
                rootActivity,
                [],
                [],
                new WorkflowStrategyOptions { PersistenceMode = persistenceMode })
        };

    private static InputDefinition WorkflowInput(
        string name,
        TypeReference type,
        bool isRequired,
        JsonElement? defaultValue = null,
        string? defaultSyntax = null) =>
        new(
            ReferenceKey: $"input-{name}",
            Name: name,
            Type: type,
            StorageDriverType: null,
            DisplayName: name,
            Category: null,
            IsNullable: !isRequired,
            IsRequired: isRequired,
            DefaultValue: defaultValue,
            DefaultSyntax: defaultSyntax);

    private static ActivityNode Node(string nodeId, params WorkflowArgumentState[] inputs) =>
        new(nodeId, "activity-write-line", inputs, Outputs: []);

    private static ActivityNode WriteLinesNode(string nodeId, params WorkflowArgumentState[] inputs) =>
        new(nodeId, "activity-write-lines", inputs, Outputs: []);

    private static ActivityNode SequenceNode(
        string nodeId,
        IReadOnlyCollection<ActivityNode> activities,
        IReadOnlyCollection<Elsa.Expressions.Core.Models.VariableDefinition>? variables = null,
        string activityVersionId = "activity-sequence") =>
        new(
            nodeId,
            activityVersionId,
            Inputs: [],
            Outputs: [],
            Structure: new ActivityNodeStructure(
                SequenceActivity.StructureKind,
                SequenceActivity.StructureSchemaVersion,
                Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(new SequenceAuthoredStructure(activities, variables))));

    private static ActivityNode FlowchartNode(string nodeId, IReadOnlyCollection<ActivityNode> activities) =>
        new(
            nodeId,
            "activity-flowchart",
            Inputs: [],
            Outputs: [],
            Structure: new ActivityNodeStructure(
                FlowchartActivity.StructureKind,
                FlowchartActivity.StructureSchemaVersion,
                Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(new FlowchartAuthoredStructure(activities))));

    private static ActivityDefinitionVersionPublication SourceOwnedPublication(
        ActivityDefinitionVersion version,
        ActivityDefinitionVersionResolutionKind resolutionKind) => new()
    {
        Id = version.Id,
        DefinitionVersionId = version.Id,
        DefinitionId = version.DefinitionId,
        Version = version.Version,
        ActivityTypeKey = version.Definition!.ActivityTypeKey,
        ResolutionKind = resolutionKind,
        Contract = new DesignActivityContract("1", [], [], []),
        Provider = new(version.ProviderKey, version.ProviderSchemaVersion, version.DescriptorPayload),
        TemplateId = "source-owned-template",
        TemplateHash = "source-owned-hash",
        SourceReferenceId = "source-owned-reference",
        ProviderFingerprint = "source-owned-fingerprint",
        DirectDependencyCount = 0,
        ClosedTemplateCount = 0,
        RuntimeRequirements = []
    };

    private static Elsa.Activities.Runtime.Core.Models.ActivityContract BoundaryRuntimeContract(
        bool hasValueInput,
        string valueTypeAlias = "Int32",
        Elsa.Activities.Runtime.Core.Models.SideEffectProfile sideEffectProfile = Elsa.Activities.Runtime.Core.Models.SideEffectProfile.External,
        string outputProjectionKey = "Result",
        string inputKey = "value",
        string? inputName = null,
        bool inputIsRequired = true,
        bool inputIsNullable = false,
        IReadOnlyCollection<Elsa.Activities.Runtime.Core.Models.ActivityInputContract>? additionalInputs = null)
    {
        var descriptor = JsonSerializer.SerializeToElement(new { plan = 1 });
        var valueType = new ValueTypeDescriptor("Object");
        var inputs = (hasValueInput
                ? new[]
                {
                    new Elsa.Activities.Runtime.Core.Models.ActivityInputContract(
                        inputKey,
                        inputName ?? "Value",
                        new ValueTypeDescriptor(valueTypeAlias),
                        isRequired: inputIsRequired,
                        isNullable: inputIsNullable,
                        hasDefault: false,
                        defaultValue: null,
                        policy: ActivityValuePolicy.Default)
                }
                : [])
            .Concat(additionalInputs ?? [])
            .ToArray();
        return new Elsa.Activities.Runtime.Core.Models.ActivityContract(
            "test.boundary",
            "1",
            "test.boundary",
            descriptor,
            inputs,
            new ActivityResultContract(
                valueType,
                isRequired: true,
                policy: ActivityValuePolicy.Default with { Lifecycle = ActivityValueLifecycle.Result },
                projections: [new ActivityResultProjectionContract(
                    outputProjectionKey,
                    "$",
                    valueType,
                    isRequired: true,
                    policy: ActivityValuePolicy.Default with { Lifecycle = ActivityValueLifecycle.Result })]),
            [ActivityOutcomes.Done],
            new ActivityActivationRequirement("test.boundary", "test"),
            sideEffectProfile);
    }

    private static WorkflowArgumentState Text(string value) =>
        new("Text", ArgumentValue.FromClr(value, "Literal"), null, null, null, null);

    private static WorkflowArgumentState JavaScriptText(string expression) =>
        new("Text", ArgumentValue.FromClr(expression, "JavaScript"), null, null, null, null);

    private static WorkflowArgumentState VariableText(JsonElement reference) =>
        new("Text", ArgumentValue.FromClr(reference, "Variable"), null, null, null, null);

    private static WorkflowArgumentState ObjectLines(IReadOnlyCollection<string> lines) =>
        new("Lines", ArgumentValue.FromClr(JsonSerializer.SerializeToElement(lines), "Object"), null, null, null, null);

    private static ActivityDefinitionVersion ActivityVersion(string id, string inputName, TypeReference inputType) =>
        ActivityVersion(
            id,
            "Test.WriteLine",
            [new InputDefinition(inputName, inputName, inputType, null, inputName, null, IsNullable: true)]);

    private static ActivityDefinitionVersion ActivityVersion(string id, string activityTypeKey, IReadOnlyCollection<InputDefinition>? inputs = null) =>
        new("1.0.0", "activity-definition-1")
        {
            Id = id,
            Definition = new ActivityDefinition
            {
                Id = "activity-definition-1",
                ActivityTypeKey = activityTypeKey,
                Category = "Test"
            },
            ProviderKey = WellKnownRuntimeActivityConsumers.ClrActivity,
            ProviderSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            ConsumerKey = WellKnownRuntimeActivityConsumers.ClrActivity,
            ConsumerSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            DescriptorPayload = Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(new ClrActivityDescriptor(
                id switch
                {
                    "activity-probe" => TypeAliasConvention.CanonicalAlias(typeof(ResumeProbeActivity)),
                    _ => TestActivityAliases.ForActivityVersionId(id)
                })),
            Inputs = inputs ?? []
        };

    private static ActivityDefinitionVersion GhostAliasActivityVersion() =>
        ClrActivityVersion("activity-ghost", "Test.Ghost", "Test.UnregisteredActivity");

    private static ActivityDefinitionVersion ContractlessActivityVersion() =>
        ClrActivityVersion("activity-contractless", "Test.Contractless", TypeAliasConvention.CanonicalAlias(typeof(ContractlessActivity)));

    private static ActivityDefinitionVersion ClrActivityVersion(string id, string activityTypeKey, string typeAlias) =>
        new("1.0.0", $"{id}-definition")
        {
            Id = id,
            Definition = new ActivityDefinition
            {
                Id = $"{id}-definition",
                ActivityTypeKey = activityTypeKey,
                Category = "Test"
            },
            ProviderKey = WellKnownRuntimeActivityConsumers.ClrActivity,
            ProviderSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            ConsumerKey = WellKnownRuntimeActivityConsumers.ClrActivity,
            ConsumerSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            DescriptorPayload = Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(new ClrActivityDescriptor(typeAlias)),
            Inputs = []
        };

    // Resolvable CLR type that declares no IActivityResult<T>: contract projection yields null, which the
    // publish-time VF-ACT-001 gate must refuse.
    private sealed class ContractlessActivity;

    private sealed class ContractStrippingEnricher : IExecutableNodeMetadataEnricher
    {
        public async ValueTask<ExecutableNode> EnrichAsync(
            WorkflowExecutableCompileRequest request,
            WorkflowExecutableCompileSource source,
            ExecutableNode rootActivity,
            CancellationToken cancellationToken = default) =>
            (await EnrichCompilationAsync(request, source, rootActivity, cancellationToken)).RootActivity;

        public ValueTask<ExecutableCompilationEnrichment> EnrichCompilationAsync(
            WorkflowExecutableCompileRequest request,
            WorkflowExecutableCompileSource source,
            ExecutableNode rootActivity,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ExecutableCompilationEnrichment(Strip(rootActivity), []));

        private static ExecutableNode Strip(ExecutableNode node) => new(
            node.ExecutableNodeId,
            node.AuthoredActivityId,
            node.ActivityType,
            node.ActivityTypeVersion,
            node.Descriptor,
            node.InputBindings,
            node.OutputCaptures,
            node.Metadata,
            node.ChildSlots.Select(slot => new ExecutableChildSlot(
                slot.Name,
                slot.Activities.Select(Strip).ToArray())).ToArray(),
            node.Structure);
    }

    private sealed class RuntimeVariableStructureProjection
    {
        public IReadOnlyCollection<RuntimeVariableDeclaration> Variables { get; init; } = [];
    }

    private static ActivityDefinitionVersion LegacyTriggerActivityVersion() =>
        LegacyTriggerActivityVersion(typeof(LegacyTriggerActivity));

    private static ActivityDefinitionVersion LegacyTriggerActivityVersion(Type activityType) =>
        new("1.0.0", "legacy-trigger-definition")
        {
            Id = "activity-legacy-trigger",
            Definition = new ActivityDefinition
            {
                Id = "legacy-trigger-definition",
                ActivityTypeKey = activityType.FullName!,
                Category = "Test"
            },
            ProviderKey = WellKnownRuntimeActivityConsumers.ClrActivity,
            ProviderSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            ConsumerKey = WellKnownRuntimeActivityConsumers.ClrActivity,
            ConsumerSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            DescriptorPayload = JsonSerializer.SerializeToElement(
                new ClrActivityDescriptor(TypeAliasConvention.CanonicalAlias(activityType)),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            ExecutionType = ActivityExecutionType.Action,
            Inputs = []
        };

    [TriggerActivity]
    private sealed class LegacyTriggerActivity : IActivityResult<ActivityUnit>
    {
        public const string ActivityType = "Elsa.Test.LegacyTrigger";
    }

    private static IActivityStructureService ActivityStructureService()
    {
        var services = new ServiceCollection();
        services.AddScoped<IActivityStructureService, DefaultActivityStructureService>();
        new ActivitiesSequenceFeature().ConfigureServices(services);
        new ActivitiesFlowchartFeature().ConfigureServices(services);

        return services.BuildServiceProvider().GetRequiredService<IActivityStructureService>();
    }

    private sealed class ThrowingVersionStore : IWorkflowDefinitionVersionStore
    {
        public Task<WorkflowDefinitionVersion> GetWithDefinitionAsync(string versionId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Draft snapshot compilation must not read durable workflow definition versions.");

        public Task<WorkflowDefinitionVersion> GetAsync(string versionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkflowDefinitionVersion?> FindByIdAsync(string versionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkflowDefinitionVersion?> FindLatestVersionAsync(string definitionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkflowDefinitionVersion>> ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(string definitionId, string semVerSortKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class EmptyActivityPublicationStore : IActivityDefinitionVersionPublicationStore
    {
        public Task<ActivityDefinitionVersionPublication?> FindAsync(string definitionVersionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<ActivityDefinitionVersionPublication?>(null);

        public Task<IReadOnlyList<ActivityDefinitionVersionPublication>> ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ActivityDefinitionVersionPublication>>([]);
    }

    private sealed class EmptyActivityTemplateReader : IExecutableActivityTemplateReader
    {
        public ValueTask<ExecutableActivityTemplate?> FindAsync(string templateId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<ExecutableActivityTemplate?>(null);

        public ValueTask<ExecutableActivityTemplate?> FindByHashAsync(string templateHash, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<ExecutableActivityTemplate?>(null);

        public ValueTask<RuntimeStorePage<ExecutableActivityTemplate>> ListPageAsync(RuntimeStorePageRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TestRuntimeStorePages.Page(request, Array.Empty<ExecutableActivityTemplate>(), template => template.TemplateId, "activity-template"));
    }

    private sealed class EmptySourceReferenceReader : IWorkflowExecutableSourceReferenceReader
    {
        public ValueTask<WorkflowExecutableSourceReference?> FindAsync(string sourceReferenceId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<WorkflowExecutableSourceReference?>(null);

        public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListByArtifactPageAsync(WorkflowExecutableSourceReferenceArtifactPageQuery query, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TestRuntimeStorePages.Page(query, Array.Empty<WorkflowExecutableSourceReference>(), reference => reference.SourceReferenceId, $"source-reference:artifact:{query.ArtifactId}"));

        public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListPageAsync(WorkflowExecutableSourceReferencePageQuery query, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TestRuntimeStorePages.Page(query, Array.Empty<WorkflowExecutableSourceReference>(), reference => reference.SourceReferenceId, TestRuntimeStorePages.SourceReferenceQueryBinding(query)));

        public ValueTask<IReadOnlyCollection<string>> ListUnreferencedArtifactIdsAsync(WorkflowExecutableArtifactCandidateBatch candidates, DateTimeOffset now, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TestRuntimeStorePages.UnreferencedArtifactIds(candidates, Array.Empty<WorkflowExecutableSourceReference>(), now));
    }

    private sealed class SinglePublicationStore(ActivityDefinitionVersionPublication publication) : IActivityDefinitionVersionPublicationStore
    {
        public Task<ActivityDefinitionVersionPublication?> FindAsync(string definitionVersionId, CancellationToken cancellationToken = default) => Task.FromResult(definitionVersionId == publication.DefinitionVersionId ? publication : null);
        public Task<IReadOnlyList<ActivityDefinitionVersionPublication>> ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityDefinitionVersionPublication>>(definitionId == publication.DefinitionId ? [publication] : []);
    }

    private sealed class ReusableTemplateReader(ExecutableActivityTemplate template) : IExecutableActivityTemplateReader
    {
        public ValueTask<ExecutableActivityTemplate?> FindAsync(string templateId, CancellationToken cancellationToken = default) => ValueTask.FromResult(templateId == template.TemplateId ? template : null);
        public ValueTask<ExecutableActivityTemplate?> FindByHashAsync(string templateHash, CancellationToken cancellationToken = default) => ValueTask.FromResult(templateHash == template.TemplateHash ? template : null);
        public ValueTask<RuntimeStorePage<ExecutableActivityTemplate>> ListPageAsync(RuntimeStorePageRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TestRuntimeStorePages.Page(request, new[] { template }, candidate => candidate.TemplateId, "activity-template"));
    }

    private sealed class ReusableSourceReader(WorkflowExecutableSourceReference reference) : IWorkflowExecutableSourceReferenceReader
    {
        public ValueTask<WorkflowExecutableSourceReference?> FindAsync(string sourceReferenceId, CancellationToken cancellationToken = default) => ValueTask.FromResult(sourceReferenceId == reference.SourceReferenceId ? reference : null);
        public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListByArtifactPageAsync(WorkflowExecutableSourceReferenceArtifactPageQuery query, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TestRuntimeStorePages.Page(query, query.ArtifactId == reference.ArtifactId ? new[] { reference } : Array.Empty<WorkflowExecutableSourceReference>(), candidate => candidate.SourceReferenceId, $"source-reference:artifact:{query.ArtifactId}"));
        public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListPageAsync(WorkflowExecutableSourceReferencePageQuery query, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TestRuntimeStorePages.Page(query, (query.Scope is null || reference.Scope == query.Scope) && (!query.LiveOnly || reference.IsLive(query.Now!.Value)) ? new[] { reference } : Array.Empty<WorkflowExecutableSourceReference>(), candidate => candidate.SourceReferenceId, TestRuntimeStorePages.SourceReferenceQueryBinding(query)));
        public ValueTask<IReadOnlyCollection<string>> ListUnreferencedArtifactIdsAsync(WorkflowExecutableArtifactCandidateBatch candidates, DateTimeOffset now, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TestRuntimeStorePages.UnreferencedArtifactIds(candidates, new[] { reference }, now));
    }

    private static ExecutableNodeMetadataEnricher MetadataEnricher(params IExecutableCompilationSource[] sources) =>
        new(new CollectingInlineEventPublisher(sources));

    private sealed class FixedMetadataSource(string nodeId, string key, string value) : IExecutableCompilationSource
    {
        public ValueTask<ExecutableCompilationContribution> GetContributionAsync(
            ExecutableCompilationContext context,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ExecutableCompilationContribution(
                nodeMetadata: [new ExecutableNodeMetadataClaim(nodeId, key, value)]));
    }

    private sealed class FixedDependencySource(IReadOnlyCollection<ExecutableDependencyClaim> claims) : IExecutableCompilationSource
    {
        public ValueTask<ExecutableCompilationContribution> GetContributionAsync(
            ExecutableCompilationContext context,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ExecutableCompilationContribution(dependencies: claims));
    }

    private sealed class CollectingInlineEventPublisher(IEnumerable<IExecutableCompilationSource> sources) : IInlineEventPublisher
    {
        private readonly CollectExecutableCompilation _handler = new(sources);

        public Task Publish(IEvent @event, CancellationToken cancellationToken = default) =>
            _handler.Handle(Assert.IsType<ExecutableCompilationCollecting>(@event), cancellationToken);
    }

    private sealed class PinnedSideEffectProfileEnricher(Elsa.Activities.Runtime.Core.Models.SideEffectProfile profile) : IExecutableNodeMetadataEnricher
    {
        public ValueTask<ExecutableNode> EnrichAsync(
            WorkflowExecutableCompileRequest request,
            WorkflowExecutableCompileSource source,
            ExecutableNode rootActivity,
            CancellationToken cancellationToken = default)
        {
            var contract = rootActivity.ActivityContract ?? throw new InvalidOperationException("The test activity must have a pinned contract.");
            var replacement = new Elsa.Activities.Runtime.Core.Models.ActivityContract(
                contract.ActivityTypeKey,
                contract.ContractVersion,
                contract.DescriptorKind,
                contract.DescriptorPayload,
                contract.Inputs.Values,
                contract.Result,
                contract.Outcomes,
                contract.Activation,
                profile);
            var node = new ExecutableNode(
                rootActivity.ExecutableNodeId,
                rootActivity.AuthoredActivityId,
                rootActivity.ActivityType,
                rootActivity.ActivityTypeVersion,
                rootActivity.Descriptor,
                rootActivity.InputBindings,
                rootActivity.OutputCaptures,
                rootActivity.Metadata,
                rootActivity.ChildSlots,
                rootActivity.Structure,
                replacement,
                rootActivity.IntrinsicKind,
                rootActivity.IntrinsicVariable);
            return ValueTask.FromResult(node);
        }
    }
}
