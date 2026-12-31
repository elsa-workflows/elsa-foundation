# Paced Calls API extension points

`PacedCallsApiFeature` adds an HTTP API for the people who look after the calls of
[Paced Calls](../Core/EXTENSION_POINTS.md). It is optional: the module works the same without it.

| Request | Does | Permission |
| --- | --- | --- |
| `GET /paced-calls/endpoints` | Shows every endpoint that ever got a call: how many calls wait and are under way, since when the oldest one waits, and since when the endpoint is closed or paused | `paced-calls:read` |
| `GET /paced-calls/endpoints/{name}/waiting-calls` | Shows the waiting calls in the order they are due, with their run, attempts and last failure. `count` is 1 to 200, 50 by default. Pass `next` of a page as `after` for the page that follows | `paced-calls:read` |
| `POST /paced-calls/endpoints/{name}/pause` | Holds the calls of the endpoint. Calls under way finish. Waiting calls grow older, and give up when their time is over | `paced-calls:manage` |
| `POST /paced-calls/endpoints/{name}/resume` | Goes on, within the limits of the endpoint | `paced-calls:manage` |
| `POST /paced-calls/waiting-calls/{id}/retry` | Makes the call due now, with all its attempts ahead of it again. The gate still decides when it goes out | `paced-calls:manage` |
| `POST /paced-calls/waiting-calls/{id}/reject` | Ends the call. Its activity goes on with the outcome Rejected and the `reason` from the body, `{ "reason": "..." }` | `paced-calls:manage` |

`paced-calls:manage` includes `paced-calls:read`. An unknown endpoint or call gives 404, and a call that is under way or
has a result gives 409. What a call sends is never shown.

A call that shows `mayHaveArrived` got no answer to an earlier attempt, so the endpoint may have acted on it. Look there
before you reject it.

Every change writes an [audit event](../../../../docs/reference/audit-events.md) that says who made it. The API uses
`IPacedCallBacklog`, so it works with every store that implements it.
