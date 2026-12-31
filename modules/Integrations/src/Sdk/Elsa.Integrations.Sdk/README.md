# Elsa.Integrations.Sdk

Elsa Integrations SDK v1. Elsa 4 only. Preview pin: base types are not contract-stable until GA (ADR 0080 D4).

One NuGet package per connector contains activity classes and one extension method that registers them with `AddActivity<T>()`. The registration reads the class's attributes; there is no second catalog and no manifest file.

## Retry timing

Slack and Microsoft 365 decide which requests are safe to repeat. Both use the scoped
`ConnectorRetryPolicy` registered by `AddElsaIntegrationsRuntime`. It reads absolute
`Retry-After` dates and waits using the host's `TimeProvider`, falling back to the system
clock. The default allows three attempts, with at most 30 seconds per wait and 60 seconds
in total. Register a policy before adding the connector to supply different limits.

## Contract

1. **One registration.** The host calls the connector's extension method, which calls `AddActivity<T>()` for each class. An unregistered class is not in the catalog and does not run.
2. **Versions** come from `[Version]`, then informational, then assembly version. The package does not declare a competing version.
3. **Field tiers** use `[ActivityInput(Tier = InputTier.Essential|Optional|Setting)]` on the activity descriptor contract.
4. **Icons** use `[Activity("Vendor.Key", Icon = …)]` (lucide name, `asset:<package>/<path>`, `ext:<name>`).
5. **Secrets** use `[ActivityInput(IsCredential = true)]` and `[RefusesSecretBinding]`. The build of a project that references this package warns (`VFAUTHGEN003`) about an unmarked text input with a name such as `ApiKey` or `Password`. Runtime values resolve per activation, tenant-scoped and uncached, through `ISecretValueResolver`. This package does not wrap or cache that resolver.
6. **Service connections** are `Elsa.Connections`: `[ActivityConnection]`, `ConnectionReference`, `SensitiveValue`, `ConnectionUnavailable`, and the `http` type (api-key, basic, bearer). This SDK does not ship those types. Administration uses `ConnectionsPermissions` (`connections:manage`, `connections:bind-secret`, `connections:test`); this package adds no extra right. Host named credentials (`Elsa:Credentials:<name>`, #2810) are also not this package.
7. **Authenticated HTTP client.** HTTP connectors take `IHttpClientFactory` and `IHttpConnectionApplicator` and call `ApplyConnectionAsync` on the outbound `HttpRequestMessage` before send. `AddElsaIntegrationsRuntime` registers the named `Elsa.Activities.Http` client (`HttpActivityConstants.HttpClientName`) with `RemoveAllLoggers` + `HttpActivityClientLogger`, and the unbound applicator when Connections is not composed. It does not add an auth handler on that client. `AddConnectionsWorkflows()` replaces the applicator and already owns the named client's redirect handler.
8. **Design/runtime split.** Connection-type descriptors and the connection catalog live on Connections. This package has no design-time connection schema for the runtime to load.
9. **Loading.** Activities only. This package registers no `IShellFeature`, hosted service, or EF context. Packages are intended to be collectible; collectible loading is unproven (ADR 0068).
10. **No shims.** Elsa 4 only. No Elsa 3 compatibility layer.

## When it is unclear whether a message was sent

Mail, Teams and Slack recognise no key, so nothing can tell whether a message went out when the host dies during the send or the
answer is lost. The send activities have an **If uncertain** input for that:

| Choice | After a crash | After a lost answer |
|---|---|---|
| **Send again** (default) | Sends the message once more, so it can arrive twice | Faults with the error. Microsoft Graph's 503 is tried again first, up to three times in all |
| **Fail** | Sends nothing and faults with `DeliveryUnknown` | Faults with `DeliveryUnknown` |
| **Continue as unknown** | Sends nothing and takes the `Unknown` outcome | Takes the `Unknown` outcome |

- Connect `Unknown`, for example to a user task. An outcome without a connection ends its path without an error. Use **Fail** in a
  sequence, which follows no outcomes.
- A lost answer is a connection that breaks after it opened, a send that takes more than two minutes with its waits for a rate limit, a 5xx, or an answer that can't be read.
  A 4xx, or a 503 with `Retry-After`, is an ordinary fault, because the service refused the message.
- On `Unknown` the activity has no result, so its outputs and the variables they are saved to become null.
- An uncertain message may never have been sent: the host can die just before the send.
- An operator who retries the activity sends the message again.

For your own activity, create one `DeliveryTracker` per execution. Call `delivery.DeliverAsync(context, IfUncertain, send)`
and use the same tracker's `SendAsync` inside `send`. Pass the cancellation token through to each request.
Check `delivery.MayRepeat` before retrying a request.

Mark the activity `[Background]` so it receives the count of lost attempts. Declare both `DeliveryOutcomes` and
make outputs optional. Set the answer timeout on `DeliverAsync`. A timeout on `[Background]` ends the activity
before it can apply the author's choice.

## Usage

```csharp
services.AddElsaIntegrationsRuntime(); // plus the host's ISecretValueResolver
// Compose AddConnectionsWorkflows when bound http connections must resolve.
```

```csharp
[Activity("Acme.Ping", Icon = "plug")]
[Version("1.0.0")]
public sealed class Ping(IHttpClientFactory httpClientFactory, IHttpConnectionApplicator connectionApplicator)
    : ConnectorActivity<string>(httpClientFactory, connectionApplicator)
{
    [ActivityInput(Key = nameof(Connection), DisplayName = "Connection", Tier = InputTier.Essential)]
    [ActivityConnection(ConnectionType = "http")]
    public ConnectionReference? Connection { get; set; }

    [ActivityInput(Tier = InputTier.Essential)]
    public string Url { get; set; } = "https://example.com/health";

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url);
        await ApplyConnectionAsync(request, Connection, context.CancellationToken);
        using var response = await CreateHttpClient().SendAsync(request, context.CancellationToken);
        return Complete(await response.Content.ReadAsStringAsync(context.CancellationToken));
    }
}
```

```csharp
public static IServiceCollection AddAcmeConnector(this IServiceCollection services)
{
    services.AddElsaIntegrationsRuntime();
    return services.AddActivity<Ping>();
}
```

Scaffold with `dotnet new elsa-connector`. Test with `ConnectorHarness` from `Elsa.Integrations.Sdk.Testing`: `harness.Secrets.Add(...)` and `harness.Connections.Add(name, scheme, credential)` register the in-memory stores. Pass `Create(configure: ...)` to replace the applicator.
