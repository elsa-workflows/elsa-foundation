# Paced Calls extension points

| Surface | Purpose |
| --- | --- |
| `PacedCallsFeature` | Shell feature `PacedCalls`: the activity and the worker that sends the calls. It needs a store: enable `PacedCallsEntityFrameworkCore` or register an `IPacedCallStore` and an `IPacedCallBacklog`. |
| `SendPacedCall` | The activity `Elsa.SendPacedCall`. It hands a call over, waits durably for its result and ends with the outcome `Accepted`, `Rejected`, `GaveUp` or `Unknown`. |

A run can wait for 64 calls at the same time: the engine allows no more tracked waits. Send a longer list in batches.

You add an endpoint [over HTTP](../Http/EXTENSION_POINTS.md) or with [your own code](../Core/EXTENSION_POINTS.md) to send
its calls. The second page also describes the rules you can replace. The [API](../Api/EXTENSION_POINTS.md) shows what
waits and lets an operator step in, and [these metrics](../../../../docs/monitoring.md#what-to-watch) show a backlog.

## How a call travels

1. The activity hands the call over in a job, which stores it while the workflow opens its wait.
2. On every host one loop per endpoint asks the store for the next call. The gate decides, so more hosts don't mean more
   calls at once.
3. When the gate is closed and the handler has a health check, one host at a time does that check instead.
4. When an earlier attempt may have arrived and the handler has a lookup, the host asks the endpoint first.
5. The host sends the call, records the result and offers it to the workflow. Until the workflow has taken the result,
   any host offers it again. Then the call is removed.

A call whose workflow has ended is removed instead of sent. A call that is under way finishes, and its result is dropped.

A stopping host starts no more calls and waits for those under way. When a host stops halfway, the call's place is freed
after `CallTimeout` plus ten seconds, and the call counts as `Unknown`.

Add an endpoint to every host before a workflow uses it: a host that doesn't know the endpoint fails the activity. Calls
of an endpoint that you remove wait until their `MaxAge` has passed and then give up, so let its calls finish first.
