# Attention Core extension points

`AddAttentionCore()` works from plain dependency injection. The application supplies logging and
`IAttentionPermissionEvaluator`. It is asked for the permission of each contributor on every call, so a caller without HTTP
gets no more than an HTTP caller.

```csharp
services.AddAttentionCore();
services.AddScoped<IAttentionPermissionEvaluator, ApplicationPermissions>();
services.AddScoped<IAttentionContributor, OverdueInvoicesContributor>();
services.Configure<AttentionOptions>(options => options.MaxItemsPerContributor = 10);
```

| Contract | Kind | Use |
| --- | --- | --- |
| `IAttentionContributor` | Contribution, any number | Reports the conditions of one area. Give it a unique ID and the permission that guards its data. |
| `IAttentionPermissionEvaluator` | Required, one | Decides whether the caller holds a permission. The API registers one that asks Elsa's identity service. |

Call `IAttentionAggregationService` to collect the items. It is not an extension point, because it enforces the permissions.

Known contributors: `ShellActivationAttentionContributor` and `ModularityAttentionContributor` in the
[API package](../Api/EXTENSION_POINTS.md), `SecretsAttentionContributor` in `Elsa.Secrets` *(cross-domain)*.

An item never carries secrets, credentials, workflow payloads, raw log properties, stack traces, telemetry attributes or
domain mutation commands, and its summary is sanitized by the contributor. The aggregator checks shape only.

A contributor that throws, takes longer than `ContributorTimeout` or exceeds its call budget is reported with a status and an
error code. The others still answer. The cause goes to the log only.
