# Company.Connector

An Elsa 4 connector package. `AddConnector` registers each activity class with `AddActivity<T>()`, which reads its inputs from the public properties and its key, version and outcomes from the attributes on the class.

Scaffolded with `dotnet new elsa-connector`.

- Field tiers: `[ActivityInput(Tier = InputTier.Essential|Optional|Setting)]`
- Key and icon: `[Activity("Company.Connector.Ping", Icon = "plug")]`. Workflows store the key, so don't change it once the package is in use
- Secrets: `[ActivityInput(IsCredential = true)]`, resolved through foundation `ISecretValueResolver` at activation
- HTTP: the named `Elsa.Activities.Http` client; apply a bound `[ActivityConnection]` through `ApplyConnectionAsync` (`IHttpConnectionApplicator`) before send
- Activities only: no `IShellFeature`, hosted services, or EF contexts
- Service connections (`[ActivityConnection]`, `ConnectionReference`, `SensitiveValue`, `ConnectionsPermissions`, the `http` type) are owned by `Elsa.Connections`
- Tests: `tests/Company.Connector.Tests/` is a sibling of `src/Company.Connector/` and references `Elsa.Integrations.Sdk.Testing` (`ConnectorHarness`, in-memory secrets and HTTP connections). Do not nest tests under the connector project directory, and do not reference those fakes from the connector package.
