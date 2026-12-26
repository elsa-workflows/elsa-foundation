# Attention API extension points

`IAttentionContributor` implementations provide items. `AttentionAggregationService`
combines the items from contributors registered in the shell.

An item never carries secrets, credentials, workflow payloads, raw log properties, stack traces, telemetry attributes or
domain mutation commands, and its summary is sanitized by the contributor. The aggregator checks shape only.

| Contributor | Composition |
| --- | --- |
| `ShellActivationAttentionContributor` | `AttentionApi` registers it when the host provides `IShellActivationDiagnostics`. It reports recorded activation failures until recovery. |
| `ModularityAttentionContributor` | Enable `ModularityAttention` with the Attention and Modularity APIs to report catalog and schema issues. |
