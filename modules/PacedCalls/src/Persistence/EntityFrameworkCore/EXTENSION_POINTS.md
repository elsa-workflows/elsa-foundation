# Paced Calls EF Core extension points

| Surface | Purpose |
| --- | --- |
| `PacedCallsEntityFrameworkCoreFeature` | Shell feature that selects the provider, connection and schema. |
| `AddPacedCallsEntityFrameworkCore` | The same for a host without shells: the store, the default rules and the migrations. |
| `PacedCallsDbContext` and its four provider contexts | The two tables and their migrations per database: `elsa_paced_calls` and `elsa_paced_endpoints`. |

The rules and the store contract are described in [Paced Calls Core](../../Core/EXTENSION_POINTS.md).

Every step that changes a gate, or starts, settles or ends a call, first locks the row of the endpoint's gate, so all hosts take turns and one
endpoint handles its steps one after the other. Different endpoints don't wait for each other. Times come from the
database clock. Each tenant has its own calls and its own limits, also when tenants call the same endpoint.

The tables are not part of the [frozen 4.0 schema](../../../../../tools/ef/README.md#the-schema-is-frozen-for-40) while
the module is a preview, so an update may ask you to create them again.
