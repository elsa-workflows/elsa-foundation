using Elsa.Diagnostics.OpenTelemetry.Core.Query;

namespace Elsa.Diagnostics.OpenTelemetry.Core;

public interface ICollectorConfigurationProvider
{
    ValueTask<CollectorConfiguration> GetAsync(CancellationToken cancellationToken = default);
}
