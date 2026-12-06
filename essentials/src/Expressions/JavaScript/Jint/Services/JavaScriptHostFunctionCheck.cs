using CShells.Lifecycle;
using Microsoft.Extensions.Logging;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>
/// Fails shell activation when a registered JavaScript function breaks the naming rule (spec 1223 FR-027): resolving
/// the catalog checks every registration and names the offending function. A library function that takes a registered
/// function's name fails here too, and each loaded library is logged: namespace, source, hash and function names,
/// never its text (spec 1252 FR-012, FR-016).
/// </summary>
internal sealed class JavaScriptHostFunctionCheck(
    JavaScriptHostFunctions functions,
    JavaScriptLibraries? libraries = null,
    ILogger<JavaScriptHostFunctionCheck>? logger = null) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        _ = functions;
        foreach (var library in libraries?.All ?? [])
        {
            logger?.LogInformation(
                "JavaScript library '{Namespace}' loaded from {Source}: hash {Hash}, functions {Functions}.",
                library.Namespace, library.Source, library.Hash, string.Join(", ", library.Functions));
        }

        return Task.CompletedTask;
    }
}
