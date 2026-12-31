# Paced Calls over HTTP extension points

`AddPacedHttpEndpoint` adds an endpoint of [Paced Calls](../Core/EXTENSION_POINTS.md) that is called over HTTP, so you
don't write a handler. Do this on every host, with the same settings.

```csharp
services.AddPacedHttpEndpoint(
    new PacedEndpoint { Name = "orders", MaxParallelCalls = 4, RecognizesRepeats = true },
    new PacedHttpSettings
    {
        BaseAddress = new Uri("https://api.example.com/v1/"),
        Connection = "orders-api",
        HealthCheckPath = "health"
    });
```

A workflow then gives the activity `SendPacedCall` a request like this. Only `path` is required.

```json
{ "method": "POST", "path": "orders", "body": { "amount": 5 }, "contentType": "application/json" }
```

The call goes to the path below `BaseAddress`, and a path that leads elsewhere is refused. A `body` that is text is sent
as it is, which suits XML. The request is stored until the call has ended, so it holds no credentials. Those come from
the HTTP Connection, at the moment of sending. Write [your own handler](../Core/EXTENSION_POINTS.md#add-an-endpoint) for
an endpoint that needs more, such as other headers or a lookup of earlier calls.

## Settings

| Setting | Purpose |
| --- | --- |
| `Connection` | The name of the HTTP Connection with the credentials. It needs the `HttpConnections` feature. A Connection whose credentials are refreshed, such as OAuth2, can't be used in the background. |
| `IdHeader` | The header with the id of the call, `Idempotency-Key` by default. Turn `RecognizesRepeats` on only when the endpoint uses it to ignore a repeat. |
| `HealthCheckPath` | A GET request that succeeds only when the endpoint can take calls. A closed gate is then tested with it. |
| `Interpret` | Your own meaning for an answer. |

`AddPacedHttpEndpoint` returns the `IHttpClientBuilder` of the endpoint, for a client certificate or a proxy. Change the
handler that is there. A new one would follow redirects, also to another host, and take credentials along.

```csharp
services.AddPacedHttpEndpoint(endpoint, settings)
    .UseSocketsHttpHandler((handler, _) => handler.Proxy = new WebProxy("http://proxy.example.com:8080"));
```

Handlers that your host adds to all its HTTP clients don't apply here, because one that retries could make the endpoint act
twice.

## What an answer means

| What happened | Result |
| --- | --- |
| 2xx | `Accepted`, with the text of the answer up to 256 KiB. A larger one is left out, and so is one that isn't text. |
| 401, 407, 408, 429, 503 | `Unavailable`: the endpoint did nothing, so the call waits. Wrong credentials close the gate until they are right again. |
| Any other 4xx | `Rejected` |
| Anything else, such as 302, 500 or 504 | `Unknown`: the endpoint may have acted before it failed. |
| No connection within a third of `CallTimeout`, at most 10 seconds | `Unavailable` |
| No credentials | `Unavailable` |
| A connection lost halfway, or no answer in time | `Unknown` |

Some proxies, such as Envoy, also answer 503 when they lose the endpoint after they passed the call on. Then the endpoint may
have acted. If yours does that and the endpoint doesn't recognize repeats, let `Interpret` return `Unknown` for a 503.

An endpoint that recognizes repeats gets an `Unknown` call again. For any other endpoint the call ends, for a person to
look into. If you know that a status is harmless at your endpoint, say so:

```csharp
Interpret = answer => answer.Status == HttpStatusCode.InternalServerError
    ? CallResult.Unavailable("The endpoint rolled the call back.")
    : answer.ToResult()
```
