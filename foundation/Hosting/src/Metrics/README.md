# Elsa.Foundation.Hosting.Metrics

`builder.AddMetricsExport()` sends the metrics of a host with Elsa shells to a monitoring tool over OpenTelemetry (OTLP), once `OTEL_EXPORTER_OTLP_ENDPOINT` is set. See [Monitor an Elsa host](../../../../docs/monitoring.md).

The package is optional. The Elsa libraries only report metrics through `System.Diagnostics.Metrics` of .NET, so a host can leave this package out and read the meters `Elsa.*` with any other tool or exporter.
