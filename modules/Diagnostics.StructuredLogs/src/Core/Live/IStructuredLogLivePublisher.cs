
namespace Elsa.Diagnostics.StructuredLogs.Core.Live;

/// <summary>
/// Publishes committed entries to the in-process feed. SSE treats these notifications only as wake hints;
/// payload and ordering always come from <see cref="Storage.IStructuredLogStore.ReadAfterAsync"/>.
/// </summary>
public interface IStructuredLogLivePublisher
{
    /// <summary>Fans a committed wake hint out to every matching local subscriber. Never blocks.</summary>
    void Publish(StructuredLogEntry entry);
}
