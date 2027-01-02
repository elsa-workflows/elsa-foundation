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

## Use something else

The Elsa libraries only use the metrics API of .NET. What sends them is a choice of the host:

- **An application that hosts Elsa with `AddElsa`** sends nothing by itself. Add the meters `Elsa.*` to the OpenTelemetry setup of the application, or read them with any other tool for .NET metrics.
- **Your own host with Elsa shells** gets the settings above from `builder.AddMetricsExport()` in the package `Elsa.Foundation.Hosting.Metrics`. Leave the package out to use another exporter. If that one uses OpenTelemetry too, also register an `IShellServiceExclusionProvider` that returns `IMetricsListener`. Otherwise each shell that runs `AddShellStartupValidation()` sends all metrics again.

## What to watch

The host sends all metrics of Elsa, the HTTP requests of ASP.NET Core, and memory, processor and thread pool of .NET. No metric carries workflow data or the id of a run. The metrics about starts and ended workflows have a tag `workload_class` for work in a [workload class](workload-classes.md). These few tell most. Prometheus writes their names with underscores, and adds the unit.

| Question | Metric | Meaning |
|---|---|---|
| Does work pile up? | `elsa.engine.starts.waiting` | New workflows that are stored and wait for this host. |
| | `elsa.engine.starts.wait` | How long a new start would wait before it begins, in milliseconds. |
| | `elsa.engine.starts.braked` | Starts that Elsa refused because the host that had to run them was behind. |
| | `elsa.engine.inbox.oldest_age` | How long ago the host read the oldest message that it still has to handle. Messages that are still in the database don't count. |
| What does a host do? | `elsa.engine.turns.active`, `elsa.engine.jobs.active` | Steps of workflows and background jobs in progress. |
| | `elsa.engine.instance.starts` | Instances whose first turn took effect here. Creating a schedule counts once, in addition to each workflow it starts. A workflow that finishes on its first turn counts as both started and finished. Resuming it adds no start. |
| | `elsa.engine.instance.outcomes` | Workflows that ended here, by `outcome`: `finished`, `faulted`, `cancelled`, or `parked` when the engine itself can't go on with one. Its rate is the throughput, or nearly so: a result whose confirmation got lost is saved but not counted. The schedules of the engine count too when they end. |
| | `elsa.engine.turn.duration`, `elsa.engine.job.duration` | How long a step took without saving it, and how long a background job took. |
| | `elsa.engine.commit.duration` | How long the database takes to save a step. |
| Do jobs wait for a host that can run them? | `elsa.engine.jobs.skipped` | Times that this host left a waiting job in the queue because it doesn't have the job's code. It rises on every look at the queue while the job waits, as long as the host has a free slot. The log names the job, or the workflow and the activity that the host lacks. |
| | `elsa.engine.jobs.stranded` | Jobs that wait in a [worker pool](architecture/job-workers.md#worker-pools) that this host is not in, by `pool`, while none has run there for a minute. |
| Is the cluster healthy? | `elsa.engine.partitions.owned` | Partitions owned by workers in this process. Some partitions can briefly have no owner [while hosts change](#replace-a-host). |
| | `elsa.engine.nodes` | How many nodes of the host take work (`state` is `running`), and how many finish what they started (`stopping`). A host runs four nodes by default, or one when the engine has a database of its own, and one more for each worker of a workload class. |
| | `elsa.engine.heartbeats.missed` | Times that a node could not renew its lease, because the database didn't answer or the host hung. Each node tries every second. |
| | `elsa.engine.lease.takeovers` | Partitions taken from a host that died, hung or was cut off. A normal stop hands them over and doesn't count. |
| | `elsa.engine.node.forced_stops` | Stops that ran out of time. |
| Do calls to [external endpoints](../modules/PacedCalls/src/Core/EXTENSION_POINTS.md) pile up? | `elsa.paced_calls.waiting`, `elsa.paced_calls.under_way` | Calls that wait and that are being sent, per `endpoint`. |
| | `elsa.paced_calls.oldest_age` | How long ago the oldest call without a result was handed over. |
| | `elsa.paced_calls.closed`, `elsa.paced_calls.paused` | 1 while the endpoint counts as down, and while a person holds its calls. |
| Are the settings in effect? | `elsa.host.settings.pending` | `1` while the settings files hold something that the shells of this host don't use, or can't be read. |
| | `elsa.host.shell_reloads` | Reloads of the shells, by `outcome`: `succeeded` or `failed`. |

The hosts share the calls to external endpoints, so each host sends the same values. Take their maximum, not their sum. They are about 15 seconds old. When shells in one host use the same endpoint name, the metrics show the highest value.

A dead host can't report itself, and a host that has to be ended after a forced stop can't either. The takeovers of the other hosts show both. After a host is gone, Prometheus still shows its last values for five minutes.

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
      - alert: ElsaStartsWait
        expr: elsa_engine_starts_wait_milliseconds{job="elsa"} > 5000
        for: 2m
      - alert: ElsaHostLost
        expr: sum(increase(elsa_engine_lease_takeovers_total{job="elsa"}[10m])) > 0
      - alert: ElsaDatabaseUnreachable
        expr: rate(elsa_engine_heartbeats_missed_total{job="elsa"}[1m]) > 0
        for: 2m
      - alert: ElsaWorkflowsFail
        expr: sum(increase(elsa_engine_instance_outcomes_total{job="elsa", outcome=~"faulted|parked"}[10m])) > 10
      - alert: ElsaEndpointBehind
        expr: max by (endpoint) (elsa_paced_calls_oldest_age_seconds{job="elsa"}) > 3600
      - alert: ElsaJobsWaitForHost
        expr: rate(elsa_engine_jobs_skipped_total{job="elsa"}[5m]) > 0 or elsa_engine_jobs_stranded{job="elsa"} > 0
        for: 15m
      - alert: ElsaServerErrors
        expr: sum(rate(http_server_request_duration_seconds_count{job="elsa", http_response_status_code=~"5..", http_route!="/health/ready"}[5m])) > 0
        for: 5m
```

- `ElsaStartsRefused`: callers start more workflows than the hosts can run. Refusing them keeps the wait below five seconds, so the next alert stays silent.
- `ElsaStartsWait`: there is more work that Elsa never refuses, such as schedules and events, than the hosts can run.
- `ElsaHostLost`: other hosts took over the work of a host that no longer answered. Nothing is lost, but interrupted steps run again. With a single host, this alert can miss a crash, because the host takes over its own work before its first export.
- `ElsaDatabaseUnreachable`: a host keeps failing to renew its lease. Without a lease it stops working until the database answers.
- `ElsaWorkflowsFail`: choose a number that is normal for your workflows.
- `ElsaEndpointBehind`: a call to an external endpoint has waited for an hour. Choose a time well below the `MaxAge` of your endpoints, because calls give up then.
- `ElsaJobsWaitForHost`: background jobs wait for a host that has their module or is in their worker pool. They wait without a limit and nothing is lost. If other hosts have the module, the first half of the rule also sees the jobs that wait for those, so drop it when your hosts differ on purpose.
- `ElsaServerErrors`: status 503 means that a host is busy or that its database is away. Elsa's log tells which.

In the first two cases, add hosts or see [PostgreSQL tuning](postgresql-tuning.md).

## Replace a host

Use `/health/live` and `/health/ready` for the orchestrator's probes. In Workbench, a ready response means the default shell
can serve requests. A workflow can start immediately and then wait for a worker to take over its partition and resume it.

Replace one host at a time. Check that work already waiting can resume before you move on to the next host.

1. Before stopping the host, start a harmless, persistent workflow with a Delay long enough to span the replacement.
   Record the run ID and expected wake time. Confirm the run is waiting on the Delay. For a [workload class](workload-classes.md),
   check that the run landed in that class. Sending a request to a host doesn't guarantee it owns the run's partition.
   If you can't confirm the outgoing host owns it, try several runs and treat the result as a sample.
2. After replacement, sum one fresh reading of `elsa.engine.partitions.owned` per live process sharing the engine database. Exclude stopped
   hosts and check that the total settles over several readings. PostgreSQL, SQL Server and MySQL start with 1,024 ordinary
   partitions. Add 64 for each number up to the highest workload class number ever used. If the
   first class is number 2, expect 1,152 partitions. A process serving several engine databases reports a combined count,
   so its gauge alone can't tell you whether one database has recovered.
3. Follow those same run IDs through completion. Compare the time each run resumed with its expected wake time and the
   delay you normally see under similar load.

If the total stays low or workflows take longer than usual to resume, pause the rollout. Check `elsa.engine.heartbeats.missed`
for lease renewal problems and `elsa.engine.starts.wait` and `elsa.engine.starts.braked` for a backlog or refused starts.
