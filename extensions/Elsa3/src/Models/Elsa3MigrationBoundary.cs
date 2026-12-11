using System.Collections.ObjectModel;

namespace Elsa3.Models;

public sealed class Elsa3WorkflowDefinitionImportInput
{
    public Elsa3WorkflowDefinitionImportInput(
        Elsa3MigrationInputKind inputKind,
        Elsa3WorkflowDefinition definition,
        string? sourceName = null,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(definition);

        if (!Elsa3MigrationCompatibility.IsAuthoredDefinitionInput(inputKind))
            throw new ArgumentException("Only Elsa 3 authored workflow definition inputs are accepted for definition import.", nameof(inputKind));

        if (sourceName is not null && string.IsNullOrWhiteSpace(sourceName))
            throw new ArgumentException("Migration source name cannot be blank.", nameof(sourceName));

        var metadataSnapshot = Elsa3MigrationMetadata.Snapshot(metadata);
        var reservedMetadataKeys = Elsa3MigrationMetadata.ReservedDiagnosticKeys.Where(metadataSnapshot.ContainsKey).ToArray();
        if (reservedMetadataKeys.Length > 0)
            throw new ArgumentException($"Migration input metadata contains reserved diagnostic keys: {string.Join(", ", reservedMetadataKeys)}.", nameof(metadata));

        InputKind = inputKind;
        Definition = definition;
        SourceName = sourceName;
        Metadata = metadataSnapshot;
    }

    public Elsa3MigrationInputKind InputKind { get; }
    public Elsa3WorkflowDefinition Definition { get; }
    public string? SourceName { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }
}

public sealed class Elsa3MigrationDiagnostic
{
    public Elsa3MigrationDiagnostic(
        Elsa3MigrationDiagnosticSeverity severity,
        string code,
        string message,
        string? path = null,
        string? guidance = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        IReadOnlyList<Elsa3MigrationPathSegment>? pathSegments = null,
        IReadOnlyList<string>? cycle = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        if (path is not null && string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Diagnostic path cannot be blank.", nameof(path));

        if (guidance is not null && string.IsNullOrWhiteSpace(guidance))
            throw new ArgumentException("Diagnostic guidance cannot be blank.", nameof(guidance));

        Severity = severity;
        Code = code;
        Message = message;
        Path = path;
        Guidance = guidance;
        Metadata = Elsa3MigrationMetadata.Snapshot(metadata);
        PathSegments = Array.AsReadOnly((pathSegments ?? []).ToArray());
        Cycle = Array.AsReadOnly((cycle ?? []).ToArray());
    }

    public Elsa3MigrationDiagnosticSeverity Severity { get; }
    public string Code { get; }
    public string Message { get; }
    public string? Path { get; }
    public string? Guidance { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }
    public IReadOnlyList<Elsa3MigrationPathSegment> PathSegments { get; }
    public IReadOnlyList<string> Cycle { get; }

    public bool IsError => Severity == Elsa3MigrationDiagnosticSeverity.Error;
}

public sealed record Elsa3MigrationPathSegment(
    Elsa3MigrationPathSegmentKind Kind,
    string Identity,
    string? Location = null);

public enum Elsa3MigrationPathSegmentKind
{
    SourceVersion,
    Node,
    DependencySourceDefinition,
    DependencySourceVersion
}

public sealed class Elsa3MigrationResult<T>
    where T : class
{
    private Elsa3MigrationResult(T? value, IReadOnlyCollection<Elsa3MigrationDiagnostic> diagnostics)
    {
        Value = value;
        Diagnostics = diagnostics;
        Succeeded = diagnostics.All(diagnostic => !diagnostic.IsError);
    }

    public bool Succeeded { get; }
    public T? Value { get; }
    public IReadOnlyCollection<Elsa3MigrationDiagnostic> Diagnostics { get; }

    public static Elsa3MigrationResult<T> Success(T value, IEnumerable<Elsa3MigrationDiagnostic>? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(value);

        var snapshot = SnapshotDiagnostics(diagnostics);
        if (snapshot.Any(diagnostic => diagnostic.IsError))
            throw new ArgumentException("Successful Elsa 3 migration results cannot carry error diagnostics.", nameof(diagnostics));

        return new Elsa3MigrationResult<T>(value, snapshot);
    }

    public static Elsa3MigrationResult<T> Failure(IEnumerable<Elsa3MigrationDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);

        var snapshot = SnapshotDiagnostics(diagnostics);
        if (snapshot.Count == 0)
            throw new ArgumentException("Failed Elsa 3 migration results require at least one diagnostic.", nameof(diagnostics));

        if (snapshot.All(diagnostic => !diagnostic.IsError))
            throw new ArgumentException("Failed Elsa 3 migration results require at least one error diagnostic.", nameof(diagnostics));

        return new Elsa3MigrationResult<T>(default, snapshot);
    }

    public static Elsa3MigrationResult<T> Failure(params Elsa3MigrationDiagnostic[] diagnostics) => Failure((IEnumerable<Elsa3MigrationDiagnostic>)diagnostics);

    private static IReadOnlyCollection<Elsa3MigrationDiagnostic> SnapshotDiagnostics(IEnumerable<Elsa3MigrationDiagnostic>? diagnostics)
    {
        var snapshot = (diagnostics ?? []).ToArray();
        if (snapshot.Any(diagnostic => diagnostic is null))
            throw new ArgumentException("Migration diagnostics cannot contain null entries.", nameof(diagnostics));

        return Array.AsReadOnly(snapshot);
    }
}

public static class Elsa3MigrationCompatibility
{
    public static bool IsAuthoredDefinitionInput(Elsa3MigrationInputKind inputKind) =>
        inputKind is Elsa3MigrationInputKind.WorkflowDefinitionExportJson
            or Elsa3MigrationInputKind.WorkflowDefinitionOriginalSource
            or Elsa3MigrationInputKind.WorkflowDefinitionStringDataRoot;

    public static bool IsLiveInstanceStateInput(Elsa3MigrationInputKind inputKind) =>
        inputKind == Elsa3MigrationInputKind.WorkflowInstanceState;

    public static Elsa3MigrationResult<T> RejectUnsupportedInputKind<T>(Elsa3MigrationInputKind inputKind, string? sourceName = null)
        where T : class
    {
        if (IsLiveInstanceStateInput(inputKind))
            return RejectLiveInstanceResume<T>(sourceName);

        if (sourceName is not null && string.IsNullOrWhiteSpace(sourceName))
            throw new ArgumentException("Migration source name cannot be blank.", nameof(sourceName));

        var metadata = new Dictionary<string, string>
        {
            ["InputKind"] = inputKind.ToString()
        };

        if (sourceName is not null)
            metadata["SourceName"] = sourceName;

        return Elsa3MigrationResult<T>.Failure(new Elsa3MigrationDiagnostic(
            Elsa3MigrationDiagnosticSeverity.Error,
            Elsa3MigrationDiagnosticCodes.UnsupportedInputKind,
            $"The import was given input of kind '{inputKind}', and it takes exported Elsa 3 workflow definitions only.",
            guidance: "Give the import exported Elsa 3 workflow definitions. The state of running Elsa 3 workflow instances cannot be imported here; moving it needs a separate tool.",
            metadata: metadata));
    }

    public static Elsa3MigrationResult<T> RejectLiveInstanceResume<T>(string? sourceName = null)
        where T : class
    {
        if (sourceName is not null && string.IsNullOrWhiteSpace(sourceName))
            throw new ArgumentException("Migration source name cannot be blank.", nameof(sourceName));

        var metadata = sourceName is null
            ? null
            : new Dictionary<string, string> { ["SourceName"] = sourceName };

        return Elsa3MigrationResult<T>.Failure(new Elsa3MigrationDiagnostic(
            Elsa3MigrationDiagnosticSeverity.Error,
            Elsa3MigrationDiagnosticCodes.LiveInstanceResumeUnsupported,
            "A running Elsa 3 workflow instance cannot continue in Elsa 4: Elsa 4 cannot resume from the state Elsa 3 saved for it.",
            guidance: "Let the running Elsa 3 instances finish in Elsa 3 before you switch over. An instance that has to continue in Elsa 4 needs a separate migration tool, one that starts it there as a new Elsa 4 workflow execution.",
            metadata: metadata));
    }
}

public static class Elsa3MigrationDiagnosticCodes
{
    public const string UnsupportedInputKind = "ELS3-MIGRATION-UNSUPPORTED-INPUT";
    public const string LiveInstanceResumeUnsupported = "ELS3-MIGRATION-LIVE-INSTANCE-UNSUPPORTED";
    public const string DefinitionMappingFailed = "ELS3-MIGRATION-DEFINITION-MAPPING-FAILED";
}

/// <summary>
/// Metadata keys a diagnostic carries as structured data, so migration tooling never parses a message (spec 1237 FR-016a).
/// </summary>
public static class Elsa3MigrationDiagnosticMetadataKeys
{
    /// <summary>
    /// The component a component diagnostic names: the Elsa 3 activity type of an unmapped activity, the function name of
    /// an undeclared function or global, the type name of an unregistered variable type, or the trimmed Elsa 3 storage
    /// driver type.
    /// </summary>
    public const string ComponentName = "ComponentName";
}

public enum Elsa3MigrationInputKind
{
    WorkflowDefinitionExportJson,
    WorkflowDefinitionOriginalSource,
    WorkflowDefinitionStringDataRoot,
    WorkflowInstanceState
}

public enum Elsa3MigrationDiagnosticSeverity
{
    Info,
    Warning,
    Error
}

internal static class Elsa3MigrationMetadata
{
    public static readonly IReadOnlyCollection<string> ReservedDiagnosticKeys = Array.AsReadOnly(new[]
    {
        "InputKind",
        "SourceName",
        "DefinitionId"
    });

    public static IReadOnlyDictionary<string, string> Snapshot(IReadOnlyDictionary<string, string>? metadata) =>
        new ReadOnlyDictionary<string, string>((metadata ?? new Dictionary<string, string>()).ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal));
}
