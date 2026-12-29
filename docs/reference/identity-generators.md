# Identity generators

For ordinary entity IDs, inject `IIdentityGenerator` from `Elsa.Primitives.Contracts` and call it when creating the entity.

```csharp
public interface IIdentityGenerator
{
    string Generate();
}
```

The host can select the strategy at composition time. [Runtime execution IDs](#runtime-execution-ids) have their own generator.

## Why the format matters

Shorter string keys reduce index size. The timestamp in a UUIDv7 key generally places new inserts near one another.
Within a millisecond, creation order is unspecified. For chronological paging, use the creation timestamp and a unique
tie-breaker in both the query and the cursor.

[Activities Design EF](../../modules/Activities/src/Design/Persistence/EntityFrameworkCore/DependencyInjection/ActivitiesDesignEntityFrameworkCoreRegistration.cs)
currently supplies `Short` when the host has not selected a generator. The
[backend convention](../contributing/backend-conventions.md#read-and-write-reliably) calls for `UuidV7` as the ordinary
default when migrating this registration. A host can still select `Short` for compact keys.
Changing the default affects future IDs. Preserve existing keys and references.

## Built-in generators

| Kind | Type | Bits | Output | Length | Sortable | Coordination | Notes |
|------|------|------|--------|--------|----------|--------------|-------|
| `Short` | `ShortIdentityGenerator` | 64 | Base62 | 11 | yes (to the ms) | none | 42-bit ms timestamp + 22 random bits. For compact identifiers. |
| `UuidV7` | `UuidV7IdentityGenerator` | 128 | hex | 32 | yes | none | RFC 9562 v7. No worker ID required. |
| `Snowflake` | `SnowflakeIdentityGenerator` | 64 | Base62 | 11 | yes (strictly increasing per worker) | per-node worker id | 41-bit ms + 10-bit worker id + 12-bit sequence. Safe at high throughput / multi-node. |
| `Guid` | `GuidIdentityGenerator` | 128 | hex | 32 | **no** | none | Random GUID. |

The catalog generators live in `Elsa.Primitives` under the `Elsa.Primitives.Identity` namespace (so every persistence layer can register them), while the `AddIdentityGenerator` selection helper lives in `Elsa.Primitives.Hosting`.

## Selecting a generator

Choose one strategy after the persistence feature has registered its fallback.
[`AddIdentityGenerator`](../../foundation/Primitives/src/Hosting/Extensions/IdentityGeneratorServiceCollectionExtensions.cs)
replaces any prior `IIdentityGenerator` registration.

```csharp
using Elsa.Primitives.Hosting.Extensions;
using Elsa.Primitives.Identity;

services.AddIdentityGenerator(IdentityGeneratorKind.UuidV7);
```

For `Short`, the 22 random bits distinguish IDs generated in the same millisecond. Collision risk rises with
the number generated in that interval. For `Snowflake`, assign a distinct `WorkerId` from 0 to 1023 to each node.
For example, on the node assigned worker 17, use this registration in place of the UUIDv7 example.

```csharp
services.AddIdentityGenerator(IdentityGeneratorKind.Snowflake, options => options.WorkerId = 17);
```

### Lifetimes

`UuidV7`, `Short`, and `Guid` are stateless and registered **scoped** (matching the existing defaults and the scoped `ISystemClock`). `Snowflake` keeps monotonic state (last timestamp + sequence) in a **singleton** `SnowflakeIdentitySequence`, while the generator itself stays scoped and supplies the clock per call — so there is no captive-dependency on the scoped clock.

## Runtime execution ids

The [runtime execution generator](../../engine/src/Runtime/Persistence/Elsa.Workflows.Runtime.Persistence/Executions/RuntimeExecutionIdGenerator.cs)
uses UUIDv7 for the execution and command IDs it creates. Keep partition-prefixed engine run references,
partitioned actor addresses and deterministic successor IDs in their required formats.
When a query spans older Base62 IDs and newer UUIDv7 IDs, use timestamps for chronology and the ID to break ties.

## Adding your own

Implement `IIdentityGenerator` and explicitly replace the existing registration.

```csharp
services.RemoveAll<IIdentityGenerator>();
services.AddScoped<IIdentityGenerator, MyIdentityGenerator>();
```

For time-ordered IDs, use an encoding whose ordinal string order matches numeric order. The built-in
64-bit generators use an ascending Base62 alphabet with a fixed width of 11 characters.

## Format compatibility

The [format tests](../../foundation/Primitives/tests/Hosting/Tests/IdentityFormatCompatibilityTests.cs)
pin the Base62 alphabet and width, the epoch and the Snowflake bit layout. Treat changes to these formats
as [stored-data changes](../serialization.md#changing-what-is-stored).
