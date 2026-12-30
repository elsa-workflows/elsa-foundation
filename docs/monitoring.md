# Monitor an Elsa host

An Elsa host can send its metrics to Prometheus, Grafana, Azure Monitor or any other tool that accepts OpenTelemetry (OTLP). This works in every image, also one with only a few modules. It is off until you name an endpoint.

## Switch it on

Set these on every host, as environment variables or in any other configuration source of the host:

| Setting | Value |
|---|---|
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Where to send the metrics, such as `http://collector:4317`. Without it, the host sends nothing. |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | `grpc` (default, usually port 4317) or `http/protobuf` (usually port 4318). |
| `OTEL_EXPORTER_OTLP_HEADERS` | Headers that the receiver asks for, such as `Authorization=Bearer <token>`. This is a secret. |
| `OTEL_METRIC_EXPORT_INTERVAL` | Milliseconds between two exports. The default is 60000. Use 15000 for the alerts below. |
| `OTEL_SERVICE_NAME` | Name of this group of hosts. The default is `elsa`. |
| `OTEL_RESOURCE_ATTRIBUTES` | Set `service.instance.id=<host name>` to recognise a host. Without it, a host gets a new random id at every start. |

They are [standard OpenTelemetry settings](https://opentelemetry.io/docs/specs/otel/configuration/sdk-environment-variables/). In Kubernetes, use the name of the pod as the instance id:

```yaml
env:
  - name: POD_NAME
    valueFrom: { fieldRef: { fieldPath: metadata.name } }
  - name: OTEL_RESOURCE_ATTRIBUTES
    value: service.instance.id=$(POD_NAME)
  - name: OTEL_EXPORTER_OTLP_ENDPOINT
    value: http://collector:4317
```

A host also sends its last metrics when it stops normally. A host that is killed sends nothing more. A receiver that is away does not hold up a running host. One that accepts the connection but never answers makes the host stop about five seconds later.

The host doesn't log a failed export. If nothing arrives, turn on the [self-diagnostics](https://github.com/open-telemetry/opentelemetry-dotnet/blob/main/src/OpenTelemetry/README.md#self-diagnostics) of OpenTelemetry.

## Choose a receiver

**Prometheus** can receive the metrics itself. Start it with `--web.enable-otlp-receiver`, and set on the host:

```bash
OTEL_EXPORTER_OTLP_ENDPOINT=http://prometheus:9090/api/v1/otlp
OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf
```

**Azure Monitor** needs an [OpenTelemetry Collector](https://opentelemetry.io/docs/collector/) in between, from the `contrib` distribution:

```yaml
receivers:
  otlp: { protocols: { grpc: { endpoint: 0.0.0.0:4317 } } }
exporters:
  azuremonitor: { connection_string: "${env:APPLICATIONINSIGHTS_CONNECTION_STRING}" }
service:
  pipelines:
    metrics: { receivers: [otlp], exporters: [azuremonitor] }
```

**Your own application** that hosts Elsa with `AddElsa` doesn't have this switch. Add the meters `Elsa.*` to the OpenTelemetry setup of the application.

## What to watch

The host sends all metrics of Elsa, the HTTP requests of ASP.NET Core, and memory, processor and thread pool of .NET. No metric carries workflow data or the id of a run. These few tell most. Prometheus writes their names with underscores, and adds the unit.

| Metric | Meaning |
|---|---|
| `elsa.engine.starts.wait` | How long a new start would wait before it begins, in milliseconds. This is the backlog in time. |
| `elsa.engine.starts.braked` | Starts that Elsa refused because the host that had to run them was behind. |
| `http.server.request.duration` | Duration and status code of every request. |
| `dotnet.process.memory.working_set` | Memory of the host. |

As Prometheus alerts, for a cluster of three hosts. `job` is the value of `OTEL_SERVICE_NAME`:

```yaml
groups:
  - name: elsa
    rules:
      - alert: ElsaHostMissing
        expr: (count(count_over_time(dotnet_process_memory_working_set_bytes{job="elsa"}[1m])) or vector(0)) < 3
        for: 2m
      - alert: ElsaStartsRefused
        expr: sum(rate(elsa_engine_starts_braked_total{job="elsa"}[5m])) > 0
        for: 2m
      - alert: ElsaServerErrors
        expr: sum(rate(http_server_request_duration_seconds_count{job="elsa", http_response_status_code="500"}[5m])) > 0
        for: 5m
```

`ElsaStartsRefused` means that the hosts get more work than they can do: add hosts, or see [PostgreSQL tuning](postgresql-tuning.md). Don't alert on the wait itself: refusing starts keeps it below five seconds, however heavy the overload. `ElsaServerErrors` leaves out 503, with which Elsa asks a caller to try again. An orchestrator should watch `/health/live` and `/health/ready` instead of metrics.
