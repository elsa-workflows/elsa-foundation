
namespace Elsa.Diagnostics.OpenTelemetry.Core;

public interface IOpenTelemetrySourceRegistry
{
    long DroppedCount { get; }
    void MarkSeen(TelemetryResource resource);
    IReadOnlyCollection<TelemetryResource> List();
}
