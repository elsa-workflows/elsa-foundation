using Elsa.Activities;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Design.Reconciliation.Clr;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Elsa.Activities.Runtime.Tasks;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ActivityServices = Elsa.Activities.ActivityServiceCollectionExtensions;
using ArgumentValue = Elsa.Expressions.Core.Models.ArgumentValue;
using VariableDefinition = Elsa.Expressions.Core.Models.VariableDefinition;
using WorkflowArgumentState = Elsa.Workflows.Design.Core.Models.ArgumentState;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>
/// Compiles a one-node workflow through the real executable compiler so the secret binding rules
/// are exercised where publication applies them. An activity class gets the catalog row that reconciliation writes for
/// its registration.
/// </summary>
// Twin: SecretBindingTestSupport in Elsa.Activities.Testing, which this project does not reference.
internal static class SecretBindingCompilerFixture
{
    public const string NodeId = "secret-node";
    public const string SecretName = "payments.api-key";

    private static readonly IActivityStructureService StructureService = new DefaultActivityStructureService([]);

    /// <summary>A secret reference as the Studio secret picker authors it.</summary>
    public static WorkflowArgumentState Secret(string inputKey, string? typeName = null) =>
        new(inputKey, SecretValue(typeName), null, null, null, null);

    public static ArgumentValue SecretValue(string? typeName = null) =>
        new(JsonSerializer.SerializeToElement(new { name = SecretName, typeName }), "Secret");

    public static ActivityNode Node(Type activityType, params WorkflowArgumentState[] inputs) =>
        new(NodeId, activityType.FullName!, inputs, Outputs: []);

    public static ActivityDefinitionVersion ActivityVersion(
        string id,
        string consumerKey,
        JsonElement descriptorPayload,
        IReadOnlyCollection<InputDefinition> inputs,
        string version = "1.0.0") =>
        new(version, $"{id}-definition")
        {
            Id = id,
            Definition = new ActivityDefinition { Id = $"{id}-definition", ActivityTypeKey = id, Category = "Test" },
            ProviderKey = consumerKey,
            ProviderSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            ConsumerKey = consumerKey,
            ConsumerSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            DescriptorPayload = descriptorPayload,
            Inputs = inputs
        };

    /// <summary>
    /// Compiles <paramref name="root"/> against a catalog holding one version per <paramref name="activityTypes"/>
    /// plus any <paramref name="otherVersions"/>.
    /// </summary>
    public static async Task<WorkflowExecutable> CompileAsync(
        ActivityNode root,
        IReadOnlyCollection<Type> activityTypes,
        IReadOnlyCollection<ActivityDefinitionVersion>? otherVersions = null,
        IReadOnlyCollection<VariableDefinition>? variables = null,
        IActivityStructureService? structures = null,
        IReadOnlyCollection<InputDefinition>? workflowInputs = null,
        Elsa.Expressions.JavaScript.Core.Contracts.IJavaScriptScriptOutcomeAnalyzer? scriptOutcomeAnalyzer = null,
        Elsa.Activities.IActivityRegistry? installedRegistry = null)
    {
        var registry = TestWellKnownTypeRegistry.Create();
        var installed = installedRegistry ?? RegistryOf(activityTypes);
        await new RegisterActivityTypesStartupTask(registry, installed, NullLogger<RegisterActivityTypesStartupTask>.Instance).ExecuteAsync(CancellationToken.None);
        var compiler = TestCompiler.Create(
            new FakeVersionStore(new WorkflowDefinitionVersion("definition-1", "1.0.0")
            {
                Id = "version-1",
                Definition = new WorkflowDefinition { Id = "definition-1", Name = "Secret bindings" },
                State = new WorkflowDefinitionState(variables ?? [], root, workflowInputs ?? [], [], null)
            }),
            new FakeActivityVersionStore([.. activityTypes.Select(type => RegisteredActivityVersion(type)), .. otherVersions ?? []]),
            structures ?? StructureService,
            registry, scriptOutcomeAnalyzer: scriptOutcomeAnalyzer, installedRegistry: installed);
        return await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            "version-1",
            WorkflowExecutableReferenceScope.Published,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            null,
            "artifact-"));
    }

    /// <summary>A compiled secret read on <paramref name="inputKey"/>, as it reaches a reader in an artifact that skipped publication.</summary>
    public static RuntimeInputBinding SecretReadBinding(string inputKey) =>
        new(
            inputKey,
            new ValueTypeDescriptor("String"),
            new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true, requiresEncryption: true),
            RuntimeInputBindingSource.SecretRead,
            secret: new RuntimeSecretReference(SecretName));

    /// <summary>Asserts a publish-time literal reader refuses a secret read with the fixed <c>VF-ACT-012</c> message.</summary>
    public static void AssertReaderRefusesSecretRead(Action read, string nodeId, string inputKey)
    {
        var exception = Assert.ThrowsAny<ArgumentException>(read);
        Assert.Contains(
            SecretBindingDiagnostics.SecretBindingRefused(nodeId, inputKey, SecretBindingRefusalReason.FixedAtPublish).Message,
            exception.Message,
            StringComparison.Ordinal);
    }

    public static Task<WorkflowExecutableCompilationException> AssertRefusedAsync(
        ActivityNode root,
        IReadOnlyCollection<Type> activityTypes,
        IReadOnlyCollection<ActivityDefinitionVersion>? otherVersions = null,
        IReadOnlyCollection<VariableDefinition>? variables = null) =>
        Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => CompileAsync(root, activityTypes, otherVersions, variables));

    /// <summary>A registry holding exactly <paramref name="activityTypes"/>, each registered as a module registers it.</summary>
    public static Elsa.Activities.IActivityRegistry RegistryOf(IEnumerable<Type> activityTypes)
    {
        var services = ActivityServices.AddActivityRegistry(new ServiceCollection());
        foreach (var activityType in activityTypes)
            typeof(ActivityServices).GetMethod(nameof(ActivityServices.AddActivity))!
                .MakeGenericMethod(activityType).Invoke(null, [services, null]);
        return services.BuildServiceProvider().CreateScope().ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>();
    }

    /// <summary>The catalog version a module's registration of <paramref name="activityType"/> reconciles to.</summary>
    public static ActivityDefinitionVersion RegisteredActivityVersion(Type activityType, string? id = null)
    {
        var source = new ClrActivityReconciliationSource(Options.Create(new ClrReconciliationOptions()), RegistryOf([activityType]));
        var row = Assert.Single(source.Read(default).AsTask().GetAwaiter().GetResult());
        return new(row.Version, $"{activityType.FullName}-definition")
        {
            Id = id ?? activityType.FullName!,
            Definition = new ActivityDefinition { Id = $"{activityType.FullName}-definition", ActivityTypeKey = row.ActivityTypeKey, Category = "Test" },
            ProviderKey = row.ProviderKey,
            ProviderSchemaVersion = row.ProviderSchemaVersion,
            ConsumerKey = row.ConsumerKey,
            ConsumerSchemaVersion = row.ConsumerSchemaVersion,
            DescriptorPayload = RegisteredPayload(row.Descriptor),
            ExecutionType = row.ExecutionType,
            Inputs = row.Inputs.ToArray(),
            Outputs = row.Outputs.ToArray(),
            DesignFacets = row.DesignFacets.ToArray()
        };
    }

    /// <summary>The catalog payload of a registered descriptor: enum members by name, as the composed payload serializer writes them.</summary>
    public static JsonElement RegisteredPayload(object descriptor) => JsonSerializer.SerializeToElement(descriptor, descriptor.GetType(), RegisteredOptions);

    private static readonly JsonSerializerOptions RegisteredOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
}
