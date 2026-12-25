using Elsa.Diagnostics.OpenTelemetry.Core.Query;

namespace Elsa.Diagnostics.OpenTelemetry.Core.Live;

public interface IOpenTelemetryLiveFeed
{
    ValueTask PublishAsync(OpenTelemetryBatch batch, CancellationToken cancellationToken = default);
    IAsyncEnumerable<OpenTelemetryStreamItem> SubscribeAsync(OpenTelemetryTraceFilter filter, CancellationToken cancellationToken = default);
}
