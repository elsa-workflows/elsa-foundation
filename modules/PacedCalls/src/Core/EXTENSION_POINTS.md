# Paced Calls Core extension points

This preview module sends calls to an external endpoint no faster than the endpoint can take, over all workflows and
hosts together. While the endpoint is down the calls wait, and when it comes back they are released gradually.
Nothing else in Elsa refers to this module, so a host without it carries nothing of it.

A call waits in the store until its endpoint's gate lets it through. The gate holds the limits and knows whether the
endpoint is up. `PacedEndpoint` describes one endpoint: its limits, timeout, retries and recovery.

## Add an endpoint

`AddPacedEndpoint<THandler>(PacedEndpoint)` adds an endpoint and the `IPacedCallHandler` that sends its calls. Settings
that can't work are refused at startup. Do this on every host, with the same settings: any host may send any call.

```csharp
services.AddPacedEndpoint<OrderHandler>(new PacedEndpoint
{
    Name = "orders",
    MaxParallelCalls = 4,
    MinInterval = TimeSpan.FromMilliseconds(100)
});
```

A handler sends a call once and says what came back. It doesn't retry, because the module does that within the limits
of the endpoint. An exception counts as `Unknown`, so a handler returns `Unavailable` when it is certain that the
endpoint did nothing with the call, and `Invalid` when it refuses to send a request that can't be right. A host that can't create the handler also
reports `Unavailable`, and that counts against the endpoint for all hosts. Turn `RecognizesRepeats` on only when the
handler sends `PacedCall.Id` along and the endpoint ignores an id that it has seen.

Operators see the reason of a failed attempt, also when it is the message of an exception. Leave out what the call sends.

For an endpoint with an HTTP API you need no handler: see [Paced Calls over HTTP](../Http/EXTENSION_POINTS.md).

A handler can do two more things, by implementing another interface next to `IPacedCallHandler`:

| Interface | Use it when | Effect |
| --- | --- | --- |
| `IPacedHealthCheck` | The endpoint has a harmless request that shows whether it works | A closed gate is tested with that request instead of with a waiting call |
| `IPacedCallLookup` | The endpoint can tell whether it has a call | A call that may have arrived is looked up first, and sent again only when it isn't there |

## Replace

Register your own implementation before `AddPacedCallRules`.

| Contract | Default | Decides |
| --- | --- | --- |
| `IRetryRule` | `BackoffRetryRule`: a growing wait, up to `MaxAttempts` | When a failed call is tried again, or that it gives up |
| `IPacingRule` | `GradualPacingRule`: closes after failures in a row, tests with one call or health check at a time, and reopens one call at a time | When the next call may start, and what each result means for the ones after it |
| `IPacedCallStore` | [EF Core](../Persistence/EntityFrameworkCore/EXTENSION_POINTS.md) | Where calls and gates are kept |
| `IPacedCallBacklog` | The same EF Core package | What an operator sees and can change, used by the [API](../Api/EXTENSION_POINTS.md) and the metrics. Whoever replaces the store replaces this too |

The rules only calculate. A store calls them while it holds the endpoint's lock, so they do no I/O and read no clock.
Another store keeps its promises by running each method as one atomic step per endpoint and by using `Start`, `CanSettle`,
`Settle`, `StopWaiting`, `Expire`, `RetryNow` and `Reject` of `PacedCall` for every change to a call. A gate
with `PausedAt` starts no calls and no health checks.

## What a result means

| `CallResultKind` | The call | The gate |
| --- | --- | --- |
| `Accepted` | Done | The endpoint is up |
| `Rejected` | Done, never repeated | The endpoint is up |
| `Invalid` | Done as `Rejected`, never sent | Nothing changes |
| `Unavailable` | Tried again until `MaxAttempts` or `MaxAge` | Counts as a failure |
| `Unknown` | Tried again only when `RecognizesRepeats` is on or the handler can look the call up. Otherwise done, for a person to look into | Counts as a failure |

A call that ends without an answer has the outcome `GaveUp` only when no attempt can have arrived. If one may have, the
outcome is `Unknown`.
