using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Mappings;
using Elsa3.Mapping.Services;
using Elsa3.Models;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.ObjectModel;
using System.Xml.Linq;
using Xunit;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

public sealed class Elsa3MigrationBoundaryTests
{
    private readonly Elsa3WorkflowDefinitionImporter _importer = CreateImporter();

    [Fact]
    public void CanonicalElsaProjects_DoNotReferenceElsa3AssembliesOrDtos()
    {
        var projectViolations = ModuleRoots.Resolve(RepoRoot, [.. ModuleRoots.Production.Where(root => root != "hosts/src")])
            .SelectMany(root => Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories))
            .Where(project => !Path.GetRelativePath(RepoRoot, project).Contains("Elsa3", StringComparison.Ordinal))
            .SelectMany(project => XDocument.Load(project).Descendants()
                .Where(element => element.Name.LocalName is "ProjectReference" or "PackageReference")
                .Select(element => element.Attribute("Include")?.Value)
                .OfType<string>()
                .Where(reference => reference.Contains("Elsa3", StringComparison.OrdinalIgnoreCase))
                .Select(reference => $"{Path.GetRelativePath(RepoRoot, project)} -> {reference}"));
        var violations = projectViolations.Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            violations.Length == 0,
            "Elsa 3 assemblies and DTOs are confined to the one-way importer boundary:" + Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Elsa3MappingProject_SharesRuntimeCoreDefaultsButNotRuntimeImplementations()
    {
        var projectPath = Path.Combine(RepoRoot, "modules", "Elsa3", "src", "Mapping", "Elsa3.Mapping.csproj");
        var references = XDocument.Load(projectPath)
            .Descendants("ProjectReference")
            .Select(reference => reference.Attribute("Include")?.Value)
            .OfType<string>()
            .Select(reference => Path.GetFileNameWithoutExtension(reference.Replace('\\', Path.DirectorySeparatorChar)))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var forbidden = references
            .Where(reference => reference.Contains(".Runtime", StringComparison.Ordinal) && reference != "Elsa.Workflows.Runtime.Core")
            .ToArray();

        Assert.Contains("Elsa.Activities.Design.Persistence.Core", references);
        Assert.Contains("Elsa.Workflows.Design.Core", references);
        Assert.Contains("Elsa.Workflows.Design.Persistence.Core", references);
        Assert.Contains("Elsa3.Models", references);
        // Spec 1232 T005 shares the domain default lookup, without a runtime implementation dependency.
        Assert.Contains("Elsa.Workflows.Runtime.Core", references);
        Assert.Empty(forbidden);
    }

    [Theory]
    [InlineData(Elsa3MigrationInputKind.WorkflowDefinitionExportJson)]
    [InlineData(Elsa3MigrationInputKind.WorkflowDefinitionOriginalSource)]
    [InlineData(Elsa3MigrationInputKind.WorkflowDefinitionStringDataRoot)]
    public void AuthoredWorkflowDefinitionInputs_AreAccepted(Elsa3MigrationInputKind inputKind)
    {
        var definition = new Elsa3WorkflowDefinition
        {
            Id = "version-1",
            DefinitionId = "definition-1",
            Name = "Imported workflow",
            Description = "Imported from Elsa 3.",
            Root = new Elsa3Activity
            {
                Id = "root",
                NodeId = "root-node",
                Name = "Root",
                Type = "Flowchart"
            }
        };

        var input = new Elsa3WorkflowDefinitionImportInput(inputKind, definition, sourceName: "workflow.json");

        Assert.Equal(inputKind, input.InputKind);
        Assert.Same(definition, input.Definition);
        Assert.True(Elsa3MigrationCompatibility.IsAuthoredDefinitionInput(inputKind));
    }

    [Fact]
    public void WorkflowInstanceState_IsRejectedForLiveResume()
    {
        var result = Elsa3MigrationCompatibility.RejectLiveInstanceResume<object>("workflow-instance.json");
        var diagnostic = Assert.Single(result.Diagnostics);

        Assert.False(result.Succeeded);
        Assert.Null(result.Value);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(Elsa3MigrationDiagnosticCodes.LiveInstanceResumeUnsupported, diagnostic.Code);
        Assert.Equal("A running Elsa 3 workflow instance cannot continue in Elsa 4: Elsa 4 cannot resume from the state Elsa 3 saved for it.",
            diagnostic.Message);
        Assert.Equal("Let the running Elsa 3 instances finish in Elsa 3 before you switch over. An instance that has to continue in Elsa 4 " +
            "needs a separate migration tool, one that starts it there as a new Elsa 4 workflow execution.", diagnostic.Guidance);
        Assert.Equal("workflow-instance.json", diagnostic.Metadata["SourceName"]);
    }

    [Fact]
    public void DefinitionImportInput_RejectsWorkflowInstanceStateKind()
    {
        var exception = Assert.Throws<ArgumentException>(() => new Elsa3WorkflowDefinitionImportInput(
            Elsa3MigrationInputKind.WorkflowInstanceState,
            new Elsa3WorkflowDefinition()));

        Assert.Contains("authored workflow definition", exception.Message);
    }

    [Fact]
    public void DefinitionImportInput_RejectsReservedDiagnosticMetadataKeys()
    {
        var exception = Assert.Throws<ArgumentException>(() => new Elsa3WorkflowDefinitionImportInput(
            Elsa3MigrationInputKind.WorkflowDefinitionExportJson,
            new Elsa3WorkflowDefinition(),
            metadata: new Dictionary<string, string> { ["InputKind"] = "caller-value" }));

        Assert.Contains("reserved diagnostic keys", exception.Message);
        Assert.Contains("InputKind", exception.Message);
    }

    [Fact]
    public void UnsupportedInputKind_CanBeRejectedWithDiagnostics()
    {
        var result = Elsa3MigrationCompatibility.RejectUnsupportedInputKind<object>(
            (Elsa3MigrationInputKind)999,
            "workflow-instance.json");
        var diagnostic = Assert.Single(result.Diagnostics);

        Assert.False(result.Succeeded);
        Assert.Equal(Elsa3MigrationDiagnosticCodes.UnsupportedInputKind, diagnostic.Code);
        Assert.Equal("999", diagnostic.Metadata["InputKind"]);
        Assert.Equal("workflow-instance.json", diagnostic.Metadata["SourceName"]);
    }

    [Fact]
    public void MigrationResult_RequiresErrorDiagnosticsForFailure()
    {
        var warning = new Elsa3MigrationDiagnostic(
            Elsa3MigrationDiagnosticSeverity.Warning,
            "ELS3-WARNING",
            "A warning.");
        var error = new Elsa3MigrationDiagnostic(
            Elsa3MigrationDiagnosticSeverity.Error,
            Elsa3MigrationDiagnosticCodes.UnsupportedInputKind,
            "An error.");

        Assert.Throws<ArgumentException>(() => Elsa3MigrationResult<object>.Failure(warning));

        var failure = Elsa3MigrationResult<object>.Failure(error);

        Assert.False(failure.Succeeded);
        Assert.IsType<ReadOnlyCollection<Elsa3MigrationDiagnostic>>(failure.Diagnostics);
        Assert.Same(error, Assert.Single(failure.Diagnostics));
    }

    [Fact]
    public void MigrationResult_FailureRequiresDiagnosticsCollection()
    {
        Assert.Throws<ArgumentNullException>(() => Elsa3MigrationResult<object>.Failure((IEnumerable<Elsa3MigrationDiagnostic>)null!));
    }

    [Fact]
    public void MigrationResult_SuccessCannotCarryErrors()
    {
        var error = new Elsa3MigrationDiagnostic(
            Elsa3MigrationDiagnosticSeverity.Error,
            Elsa3MigrationDiagnosticCodes.DefinitionMappingFailed,
            "Mapping failed.");

        Assert.Throws<ArgumentException>(() => Elsa3MigrationResult<object>.Success(new object(), [error]));
    }

    [Fact]
    public void MetadataSnapshots_AreReadOnlyAndDetachedFromInput()
    {
        var metadata = new Dictionary<string, string> { ["Source"] = "source-a" };
        var input = new Elsa3WorkflowDefinitionImportInput(
            Elsa3MigrationInputKind.WorkflowDefinitionExportJson,
            new Elsa3WorkflowDefinition
            {
                Id = "version-1",
                DefinitionId = "definition-1",
                Name = "Imported workflow",
                Root = new Elsa3Activity
                {
                    Id = "root",
                    Type = "Flowchart"
                }
            },
            metadata: metadata);

        metadata["Source"] = "source-b";

        Assert.IsType<ReadOnlyDictionary<string, string>>(input.Metadata);
        Assert.Equal("source-a", input.Metadata["Source"]);
    }

    [Fact]
    public async Task WorkflowDefinitionImporter_ReturnsDiagnosticsForMalformedDefinitions()
    {
        var input = new Elsa3WorkflowDefinitionImportInput(
            Elsa3MigrationInputKind.WorkflowDefinitionExportJson,
            new Elsa3WorkflowDefinition
            {
                Id = "version-1",
                DefinitionId = "definition-1",
                Name = "Broken workflow",
                Description = "Missing root."
            },
            sourceName: "workflow.json",
            metadata: new Dictionary<string, string> { ["TenantId"] = "tenant-1" });

        var result = await _importer.ImportAsync(input);
        var diagnostic = Assert.Single(result.Diagnostics);

        Assert.False(result.Succeeded);
        Assert.Equal(Elsa3MigrationDiagnosticCodes.DefinitionMappingFailed, diagnostic.Code);
        Assert.Contains("definition-1", diagnostic.Message);
        Assert.Equal("WorkflowDefinitionExportJson", diagnostic.Metadata["InputKind"]);
        Assert.Equal("workflow.json", diagnostic.Metadata["SourceName"]);
        Assert.Equal("tenant-1", diagnostic.Metadata["TenantId"]);
    }

    [Fact]
    public async Task WorkflowDefinitionImporter_ReturnsDiagnosticsWhenMalformedDefinitionIdIsMissing()
    {
        var input = new Elsa3WorkflowDefinitionImportInput(
            Elsa3MigrationInputKind.WorkflowDefinitionExportJson,
            new Elsa3WorkflowDefinition
            {
                Id = "version-1",
                DefinitionId = null!,
                Name = "Broken workflow",
                Description = "Missing root and definition ID."
            });

        var result = await _importer.ImportAsync(input);
        var diagnostic = Assert.Single(result.Diagnostics);

        Assert.False(result.Succeeded);
        Assert.Equal(Elsa3MigrationDiagnosticCodes.DefinitionMappingFailed, diagnostic.Code);
        Assert.Contains("<unspecified>", diagnostic.Message);
        Assert.Equal("WorkflowDefinitionExportJson", diagnostic.Metadata["InputKind"]);
        Assert.False(diagnostic.Metadata.ContainsKey("DefinitionId"));
    }

    private sealed class StubWorkflowDefinitionFactory : IWorkflowDefinitionFactory
    {
        public IWorkflowDefinition Create(string name, string? description = null, string? id = null, bool deleted = false) =>
            new WorkflowDefinitionModel(id ?? "definition-1", name, description, DeletedAt: deleted ? DateTimeOffset.UtcNow : null);
    }

    private static Elsa3WorkflowDefinitionImporter CreateImporter()
    {
        // The conversion as the Elsa3Mapping feature registers it, over a catalog that throws on every lookup.
        var services = new ServiceCollection();
        services.AddSingleton<IWellKnownTypeRegistry>(new StubWellKnownTypeRegistry());
        services.AddSingleton<IActivityDefinitionLookup>(new ThrowingActivityDefinitionLookup());
        services.AddSingleton<IObjectConverter>(new ThrowingObjectConverter());
        // The converter checks converted scripts with the JavaScript strategy (the feature depends on JavaScriptExpressions).
        new Elsa.Expressions.JavaScript.JavaScriptFeature().ConfigureServices(services);
        new Elsa3.Mapping.Elsa3MappingFeature().ConfigureServices(services);
        var scope = services.BuildServiceProvider().CreateScope();
        var mapper = new Elsa3WorkflowDefinitionToWorkflowDefinitionVersion(
            new StubWorkflowDefinitionFactory(),
            new ThrowingWorkflowDefinitionVersionFactory());
        return new Elsa3WorkflowDefinitionImporter(
            scope.ServiceProvider.GetRequiredService<Elsa3.Mapping.Conversion.IElsa3DefinitionConverter>(),
            mapper);
    }

    private sealed class ThrowingWorkflowDefinitionVersionFactory : IWorkflowDefinitionVersionFactory
    {
        public IWorkflowDefinitionVersion Create(
            IWorkflowDefinition definition,
            string version,
            WorkflowDefinitionState state,
            DateTimeOffset? sourceCreatedAt = null,
            string? id = null) =>
            throw new InvalidOperationException("The malformed definition test should fail before creating a workflow definition version.");
    }

    /// <summary>The boundary tests' definitions declare no variable with a starting value, so nothing converts one.</summary>
    private sealed class ThrowingObjectConverter : IObjectConverter
    {
        public T? ConvertTo<T>(object? value, Elsa.Serialization.Core.Options.ObjectConverterOptions? converterOptions = null) => throw Unexpected();

        public object? ConvertTo(object? value, Type targetType, Elsa.Serialization.Core.Options.ObjectConverterOptions? converterOptions = null) => throw Unexpected();

        public Elsa.Primitives.Models.Result TryConvertTo(object? value, Type targetType, Elsa.Serialization.Core.Options.ObjectConverterOptions? converterOptions = null) => throw Unexpected();

        private static InvalidOperationException Unexpected() =>
            new("The boundary tests should not convert a variable starting value.");
    }

    private sealed class StubWellKnownTypeRegistry : IWellKnownTypeRegistry
    {
        public void RegisterType(Type type, string alias)
        {
        }

        public bool TryGetAlias(Type type, out string alias)
        {
            alias = type.AssemblyQualifiedName ?? type.FullName ?? type.Name;
            return true;
        }

        public bool TryGetType(string alias, out Type type)
        {
            type = typeof(object);
            return true;
        }

        public IEnumerable<Type> ListTypes() => [typeof(object)];

        public string GetAliasOrDefault(Type type) => type.AssemblyQualifiedName ?? type.FullName ?? type.Name;

        public Type GetTypeOrDefault(string alias) => typeof(object);

        public bool TryGetTypeOrDefault(string alias, out Type type)
        {
            type = typeof(object);
            return true;
        }
    }

    private sealed class ThrowingActivityDefinitionLookup : IActivityDefinitionLookup
    {
        public Task<IActivityDefinition> GetDefinition(string idOrActivityTypeKey, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The malformed definition test should fail before resolving activity definitions.");

        public Task<IEnumerable<IActivityDefinition>> ListDefinitions(
            string? id = null,
            string? category = null,
            string? searchTerm = null,
            string? displayName = null,
            string? description = null,
            bool? tenantAgnostic = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Enumerable.Empty<IActivityDefinition>());

        public Task<IActivityDefinitionVersion> GetVersion(string versionId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The malformed definition test should fail before resolving activity versions.");

        public Task<IActivityDefinitionVersion?> FindVersion(string versionId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The malformed definition test should fail before resolving activity versions.");

        public Task<IEnumerable<ActivityDefinitionVersionSummary>> ListVersions(string definitionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Enumerable.Empty<ActivityDefinitionVersionSummary>());
    }
}
