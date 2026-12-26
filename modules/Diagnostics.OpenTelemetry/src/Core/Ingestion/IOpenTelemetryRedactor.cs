using Elsa.Diagnostics.OpenTelemetry.Core.Query;

namespace Elsa.Diagnostics.OpenTelemetry.Core.Ingestion;

public interface IOpenTelemetryRedactor
{
    OpenTelemetryBatch Redact(OpenTelemetryBatch batch);
}
