using System.Collections.Immutable;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Architecture.Tests;

// Shared with the in-memory fixture assembly. No application services are registered by this test harness.
public enum RotationGrant { Unauthenticated, Denied, Granted }
public enum RotationSelection { Default, Original, Replacement }
public sealed record RotationAttempt(RotationGrant Grant, string? Revision = null);
public sealed class RotationNotFoundException : Exception;
public sealed class RotationUnauthenticatedException : Exception;
public sealed class RotationDeniedException : Exception;
public sealed class StaleRotationException : Exception;
public sealed class RotationStorageException(string id, IOException cause)
    : Exception($"Could not rotate {id}.", cause);

public sealed record RotationInput(string Id, string Value, string Revision = "v1")
{
    public override string ToString() => $"Rotate {Id} at {Revision}";
}

public sealed class RotationProbe
{
    public string? Subject { get; set; } = "operator";
    public string? Permission { get; set; } = "secrets.rotate";
    public string Tenant { get; set; } = "tenant-a";
    public int Checks { get; set; }
    public int Invocations { get; private set; }
    public string? Implementation { get; private set; }
    public List<string> Writes { get; } = [];
    public List<string> Log { get; } = [];
    internal IOException? StoreFailure { get; private set; }

    // Only the synthetic store creates the cause. Its message never receives caller input.
    internal void MakeStoreUnavailable() => StoreFailure = new IOException("Synthetic store unavailable.");

    public bool Owns(string id) => id == "secret-1" && Tenant == "tenant-a";

    /// <exception cref="RotationStorageException">A write to the synthetic store failed.</exception>
    public Task<string> WriteAsync(string implementation, RotationInput input, CancellationToken cancellationToken)
    {
        Invocations++;
        Implementation = implementation;
        Log.Add($"Running {implementation} for {input}");
        cancellationToken.ThrowIfCancellationRequested();
        if (!Owns(input.Id))
            throw new RotationNotFoundException();
        if (input.Revision != "v1" || Writes.Count > 0)
            throw new StaleRotationException();
        if (input.Value.Length < 8)
            throw new ArgumentException("The value is too short.");
        if (StoreFailure is not null)
            throw new RotationStorageException(input.Id, StoreFailure);
        Writes.Add(input.Id);
        return Task.FromResult("v2");
    }
}

public interface IRotationExample
{
    Type Contract { get; }
    Type[] PrivateTypes { get; }
    void Register(IServiceCollection services, RotationProbe probe, RotationSelection selection, bool feature);
    Task<string> RotateAsync(IServiceProvider provider, RotationInput input, CancellationToken cancellationToken = default);
    Task<bool> PreviewAsync(IServiceProvider provider, RotationInput input, CancellationToken cancellationToken = default);
    Task<RotationAttempt> AttemptAsync(IServiceProvider provider, RotationInput input, CancellationToken cancellationToken = default);
}

internal static class EmbeddedOperationsFixture
{
    private static readonly string DirectoryPath = Path.Combine(RepoPaths.RepoRoot, "tests", "Architecture",
        "Fixtures", "EmbeddedOperations", "Rotation");
    private static readonly Lazy<IRotationExample> Compiled = new(() => Load(Contract, "RotationExample"));

    public static IRotationExample Example => Compiled.Value;
    public static string Contract => File.ReadAllText(Path.Combine(DirectoryPath, "Contract.cs"));
    public static RotationInput Input => new("secret-1", "fixture-value-canary");

    public static ServiceProvider CreateProvider(RotationProbe probe, bool replacement = false)
    {
        var services = new ServiceCollection();
        Example.Register(services, probe, RotationSelection.Default, feature: false);
        if (replacement)
            Example.Register(services, probe, RotationSelection.Replacement, feature: false);
        return services.BuildServiceProvider(validateScopes: true);
    }

    internal static (Compilation Output, ImmutableArray<Diagnostic> Diagnostics) Generate(string contract, bool client = false)
    {
        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(contract, path: "Contract.cs"), Parse("Rotation.cs") };
        if (client)
            trees.Add(Parse("Composition.cs"));

        var input = CSharpCompilation.Create("RotationFixture", trees,
            FixtureCompiler.ReferencesFor([typeof(IRotationExample).Assembly, typeof(CShells.Features.IShellFeature).Assembly,
                typeof(IServiceCollection).Assembly]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create(new EmbeddedOperationsGenerator());
        driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        return (output, diagnostics);

        static SyntaxTree Parse(string file) =>
            CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(DirectoryPath, file)), path: file);
    }

    internal static IRotationExample Load(string contract, string assemblyName)
    {
        var (output, diagnostics) = Generate(contract, client: true);
        using var buffer = new MemoryStream();
        var result = output.WithAssemblyName(assemblyName).Emit(buffer);
        if (!result.Success || diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
            throw new InvalidOperationException(string.Join(Environment.NewLine, diagnostics.Concat(result.Diagnostics)));

        buffer.Position = 0;
        var assembly = AssemblyLoadContext.Default.LoadFromStream(buffer);
        return (IRotationExample)Activator.CreateInstance(assembly.GetType("Rotation.RotationExample", throwOnError: true)!)!;
    }
}
