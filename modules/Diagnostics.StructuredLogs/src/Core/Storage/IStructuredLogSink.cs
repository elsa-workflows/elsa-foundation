
namespace Elsa.Diagnostics.StructuredLogs.Core.Storage;

/// <summary>
/// The capture-to-store boundary. The capture <c>ILoggerProvider</c> emits entries here; the default sink
/// forwards them to the store, but a persistence slice can interpose by replacing this registration.
/// </summary>
public interface IStructuredLogSink
{
    /// <summary>Emits a captured entry into the diagnostics pipeline.</summary>
    void Emit(StructuredLogEntry entry);
}
