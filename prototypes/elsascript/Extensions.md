# Extending ElsaScript

For registry discovery, application policy and execution in the durable host, see [Connected Studio](Connected.md). The examples on this page use the original fixture runner.

These APIs are experimental. Install trusted code in the application that runs and edits workflows. An import selects an export already installed in that application. It never downloads or starts code from the script's directory.

## Use an activity

```elsascript
import { calculateShippingCost as quote } from "Shipping@1.0.0"
import { upperCase } from "Resilience"

workflow Example() {
    const price = quote({ weight: 25, country: upperCase("nl") })
    if (price.outcome == "Oversize") return "Review required"
    return price.currency
}
```

Studio suggests missing exports. Accept a suggestion to insert both the call name and a named import. Undo reverses the two edits together. Existing aliases are reused. Name collisions get a suggested numeric suffix. Multiple names may share a declaration. Imports precede annotations and apply to one file. Local fixture operations and the original `parseRelease` demo are implicit.

A quoted version is a minimum within one major. The example resolves to Shipping 1.2.0. An unversioned import works when a single major is available. If there are multiple majors, choose one explicitly. Suggestions show the available majors. A missing version, ambiguous major or conflicting alias fails checking. Run `dotnet elsascript-cli.dll catalog` in the kit for available exports, signatures, slots and exclusions.

## Add a package

[Shipping](Extensions/Shipping/Activities.cs) uses only Elsa activity contracts and DI. The application installs it via `services.AddShipping()`. The activity descriptor supplies the name, version, help, inputs, outputs and outcomes. No per-activity adapter is required. [Resilience](Extensions/Resilience/Resilience.cs) references the public ElsaScript language library. The application installs it via `services.AddSingleton<IScriptExtension, Resilience>()`. The prototype host composes both by default.

In another application using this local runner, configure additional registrations before the first catalog lookup. See [the consuming test](Tests/HostActivities.cs) for a complete example.

```csharp
Contracts.Configure(services =>
{
    services.AddActivity<MyActivity>();
    services.AddSingleton<IScriptExtension, MyExtension>();
});
```

The runner freezes its service provider on first use. Production applications would own service lifetimes, tenancy and authorization. This single-process experiment assumes trusted registrations. Extension code executes in the host process. It is responsible for purity, bounded expansion and correct versioning.

| Public extension point | Responsibility |
| --- | --- |
| Elsa activity registration | Declare the activity contract and implement its normal callbacks. A fresh DI scope supplies each callback. |
| `IScriptExtension.Register(Catalog)` | Register versioned exports with signatures, parameter names and help. |
| `Export.Function` | Compute a value from copies of the input JSON values. The host checks the returned shape. |
| `Export.Block` | Declare a label, the required `body` and any required or optional named slots. Lower the invocation into ordinary checked syntax with `BlockDefinition.Expand`. |
| `BlockCall` | Access argument syntax and child bodies by slot. Use `Local` for generated identifiers that cannot collide with source variables. |

## Run the retry example

```elsascript
import { retry } from "Resilience"
import { sendInvoice } from "Shipping"

workflow Invoice() {
    const invoice = "INV-0042"
    retry({ attempts: 3, delay: 10s }) {
        sendInvoice(invoice)
    } exhausted {
        return "Delivery failed"
    }
    return "Delivered"
}
```

The grammar accepts a call with a body and contextual child blocks. The catalog supplies their meaning, including the labels **Attempt** and **After last failure**. The language checks arguments, slot names and required slots, then checks the expansion. The compiler emits Native nodes for that expansion. Studio displays the author's original structure.

Resilience implements a loop with a fault handler and a Native delay. It accepts a literal record with 1–100 total attempts and a duration literal. It retries faults only. A successful body exits immediately. After the last fault the optional child runs once. Without that child the original fault propagates. There is no final delay. In this example no invoice is sent. A receipt of `false` produces a fault and `true` completes the operation. Only use retry with work that can safely be repeated.

In the extracted kit, use Studio or start with a fresh checkpoint path.

```sh
dotnet elsascript-cli.dll run Demo/Workflows/RetryInvoice.elsa --state invoice.json
dotnet elsascript-cli.dll show invoice.json
dotnet elsascript-cli.dll resume invoice.json WAIT_ID false
dotnet elsascript-cli.dll resume invoice.json NEW_WAIT_ID true
```

Copy each ID from the latest `waits` array. The wait ID identifies a particular suspension. The key and stamp describe the event. A successful reply consumes the ID. The CLI writes state to a local file and runs each command in a fresh process. Studio retains a pending session in memory only. Neither host connects to a broker. The clock advances virtually.

## Compatibility boundaries

- Discoverable, replay-safe registered CLR leaves and stateful callbacks with one event wait per suspension are supported. The adapter checks the resolved descriptor at invocation, hydrates writable attributed properties, projects declared output paths and validates the result. Registrations without an applicable binding appear in the CLI exclusion list where detectable. Unsupported callbacks or effects fail at execution.
- String, Boolean, Int32 and Int64 map to String, Bool and Int. Arrays, lists, nullable fields and literal input defaults are supported within those shapes. Use a named record for multiple or optional inputs. A single required input also accepts the positional form. Int32 range is enforced during hydration. A single selected outcome from several declared alternatives becomes the typed `outcome` field. A scalar result with multiple outcomes uses `result`.
- Triggers, arbitrary composites, workflow-state access, dynamic outcomes, background work, credentials, connections, external effects, arbitrary CLR objects, multiple simultaneous subscriptions per callback and timed event matching are outside this adapter. A language block composes supported operations. It does not import an arbitrary composite activity.
- A release records the reachable checked structure, signatures, resolved export identities and activity contract digests. The original implicit release helper retains its 0.3 identity format. Runs also pin the source and verify the activity's persisted state version. A different resolved version can be used for a new build. Existing packages and checkpoints reject changed contracts. Keep the matching application binaries. The fingerprint cannot detect different implementation code published under identical metadata.
- NuGet package versions have an innovation suffix. Script versions are the activity or extension contract versions declared by the authors. The kit includes a private local feed and `package_smoke.py`, which restores a disposable standalone consumer from that feed with a fresh cache. These packages have not been published.
