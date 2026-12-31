# Pace calls to an external endpoint

Use Paced Calls when many workflows call one external system that can only take so much, or that is sometimes down.
The calls of all workflows on all hosts then share one limit. During an outage they wait instead of failing, and
afterwards they go out gradually. When the system can take whatever you send, `SendHttpRequest` is simpler.

This is an optional preview module. Nothing in Elsa depends on it.

## Turn it on

You need the packages `Elsa.PacedCalls` and `Elsa.PacedCalls.Persistence.EntityFrameworkCore`, and `Elsa.PacedCalls.Http`
for an endpoint with an HTTP API. The calls are kept in two tables of the module, in the database you choose.

First describe your endpoint in a shell feature of your own. This one takes at most 4 calls at a time and 10 per second:

```csharp
[ShellFeature(name: "OrderSystem", DependsOn = ["PacedCalls"])]
public sealed class OrderSystemFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services) => services.AddPacedHttpEndpoint(
        new PacedEndpoint
        {
            Name = "orders",
            MaxParallelCalls = 4,
            MinInterval = TimeSpan.FromMilliseconds(100),
            RecognizesRepeats = true
        },
        new PacedHttpSettings { BaseAddress = new Uri("https://orders.example.com/v1/") });
}
```

In an Elsa server, enable `PacedCallsEntityFrameworkCore` and your own feature on the shell. In an app with `AddElsa`,
add them after it. The other order is refused:

```csharp
builder.Services.AddElsa(elsa => elsa.UsePostgreSql(connectionString).AddWorkflow<OrderWorkflow>());
builder.Services.AddCShells(shells => shells
    .WithAssemblies(typeof(PacedCallsFeature).Assembly, typeof(PacedCallsEntityFrameworkCoreFeature).Assembly, typeof(OrderSystemFeature).Assembly)
    .ConfigureAllShells(shell => shell
        .WithFeature<PacedCallsEntityFrameworkCoreFeature>(feature =>
        {
            feature.Provider = "PostgreSql";
            feature.ConnectionString = connectionString;
        })
        .WithFeature<OrderSystemFeature>()));
```

Create the tables when you deploy, as for the rest of Elsa: `app.MigrateElsaAsync()` in an app with `AddElsa`, or
[`dotnet elsa persistence apply`](host-feeds/updating-packages.md) for a server. Without them the app doesn't start, and a
server stays up but isn't ready.

Give every host the same settings, and update all hosts before a workflow uses a new endpoint.

## Does your endpoint recognize a repeat?

Answer this before you go live. When a connection is lost halfway, nobody knows whether the endpoint did the work.

| Your endpoint | Set | After a lost answer |
| --- | --- | --- |
| Ignores a call with an id it has seen. The HTTP call sends it in the header `Idempotency-Key` | `RecognizesRepeats = true` | The call is sent again with the same id |
| Can tell whether it has a call | [A lookup](../modules/PacedCalls/src/Core/EXTENSION_POINTS.md#add-an-endpoint) in your own handler | It is looked up first, and sent again only when it isn't there |
| Neither | Nothing | The call ends as `Unknown`, for a person to look into. It is never sent twice |

## Use it in a workflow

Add the activity `SendPacedCall`, with the name of the endpoint and the request. The workflow waits without using a
thread, also over restarts, and goes on with one of these outcomes:

| Outcome | Meaning |
| --- | --- |
| `Accepted` | The endpoint did the work. `Response` holds its answer |
| `Rejected` | The endpoint refused the call, or an operator did. Trying again makes no sense |
| `GaveUp` | The call ran out of attempts or time. The endpoint did nothing |
| `Unknown` | The endpoint may have done the work |

```csharp
var call = workflow.SendPacedCall(
    endpoint: "orders",
    request: workflow.Expression<JsonElement>("JavaScript", "({ path: 'orders', body: { number: args.number } })",
        ("number", workflow.From(order => order.Number))));
```

The request is stored until the call has ended, so keep secrets out of it. In an Elsa server, credentials come
from an [HTTP Connection](../modules/PacedCalls/src/Http/EXTENSION_POINTS.md#settings). An app with `AddElsa` has no
Connections. Set them there on the HTTP client that `AddPacedHttpEndpoint` returns, such as a client certificate or a header.

## Choose the limits

| Question | Setting | Default |
| --- | --- | --- |
| How many calls at once, and how fast after each other? | `MaxParallelCalls`, `MinInterval` | 1, no minimum |
| How long may one call take? | `CallTimeout` | 30 seconds |
| How long does a failed call wait? | `RetryDelay`: first delay, growth and ceiling | 5 seconds, doubling, up to 5 minutes |
| When does a call give up? | `MaxAttempts`, `MaxAge` | 10 attempts, 1 day |
| When does the endpoint count as down? | `FailuresBeforeClosing` | 3 failures in a row |
| How often is it tested then? | `TestDelay` | 5 seconds, doubling, up to 5 minutes |

While the endpoint counts as down, only one test at a time goes out, and the waiting calls lose no attempts. They do grow
older, so choose a `MaxAge` that is longer than the longest outage you want to sit out.

All hosts take turns per endpoint, so one endpoint handles a limited number of calls per second: 45 to 90 in a measurement with
12 connections and the database on the same machine of 4 cores, on PostgreSQL, SQL Server and MySQL, and about the same with 350,000 calls
waiting. A slower connection to the database lowers it, and more hosts don't raise it. Endpoints don't slow each other down.

## Look after it

- Enable `PacedCallsApi` (package `Elsa.PacedCalls.Api`) to see what waits and why, to pause and resume an endpoint, and to
  retry or reject a call. [These are the requests](../modules/PacedCalls/src/Api/EXTENSION_POINTS.md). There is no Studio
  screen yet.
- [The metrics](monitoring.md#what-to-watch) show the size of the backlog, the oldest call and whether an endpoint is closed
  or paused, with an alert to copy.
- Pause the endpoint before planned maintenance. Calls wait, and `MaxAge` goes on counting.

## Go further

[Your own handler](../modules/PacedCalls/src/Core/EXTENSION_POINTS.md#add-an-endpoint) calls something that isn't HTTP, and
[the rules and the store](../modules/PacedCalls/src/Core/EXTENSION_POINTS.md#replace) can be replaced.
[How a call travels](../modules/PacedCalls/src/Elsa.PacedCalls/EXTENSION_POINTS.md#how-a-call-travels) explains what happens
when a host stops halfway. [This test](../modules/PacedCalls/tests/Cluster/ProviderTests/PacedCallsClusterTests.cs) shows it:
three hosts, an outage, an update, and hosts that die in the middle of a call.
