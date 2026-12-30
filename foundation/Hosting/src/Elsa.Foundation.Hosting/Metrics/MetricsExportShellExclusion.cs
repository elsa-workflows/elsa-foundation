using CShells.Hosting;
using Microsoft.Extensions.Diagnostics.Metrics;

namespace Elsa.Foundation.Hosting.Metrics;

/// <summary>
/// Keeps the metrics export in the host. A shell gets a copy of every registration of the host, and its startup validation would
/// start the copied listener: each shell then sends all metrics of the process once more, under the same name.
/// </summary>
internal sealed class MetricsExportShellExclusion : IShellServiceExclusionProvider
{
    public IEnumerable<Type> GetExcludedServiceTypes() => [typeof(IMetricsListener)];
}
