# Identity configuration (first-party auth & bearer issuance)

This is the operator-facing configuration reference for the Elsa Foundation identity stack that secures the
`Elsa.Workbench` API and issues the bearer tokens the Studio shell consumes. It covers the features you enable,
the settings each one takes, the development defaults, and the **go-live checklist** you must complete before
running outside `Development`.

For the design rationale see [`docs/plans/studio-bearer-token-issuance.md`](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/plans/studio-bearer-token-issuance.md).

## Upgrade: issuer-qualified external tokens

External subjects are scoped by tenant, provider, validated issuer and opaque subject. Existing issuer-less
non-user access and refresh tokens are refused after this upgrade; their users must sign in again. Canonical
Elsa users retain their existing subject-key format. A role/group name supplied by a provider never grants Elsa
permissions automatically: provisioning policy may assign existing saved Elsa roles when creating a user,
while later sign-ins preserve saved memberships.

## The moving parts

| Feature (shells.json key) | Role |
|---|---|
| `FoundationIdentityAbstractions` | Provider-agnostic auth/IAM contracts and the permission catalog. |
| `FoundationIdentityOidc` | External OpenID Connect / JWT-bearer provider (optional; for an upstream IdP). |
| `FoundationIdentityApi` | The provider-agnostic identity endpoints: `bootstrap`, `capabilities`, `session`, `challenge`, `logout`, `refresh`, and the `GET /_elsa/identity/token` cookie→bearer exchange. Permission checks use the shared Foundation policy path. |
| `FoundationIdentityAspNetCoreIdentity` | The provider-neutral ASP.NET Core Identity substrate (managers, principal factory, sign-in service, provider module, antiforgery). |
| `FoundationIdentityAspNetCoreIdentityEntityFrameworkCore` | EF Core-backed durable user/role stores, `SignInManager` cookie sign-in, the login page/endpoints, and configured admin seeding. |
| `FoundationIdentityOpenIddict` | OpenIddict-backed JWT access-token issuance + local bearer validation for the API surface. |

The composite scheme selector these register becomes the default authenticate/challenge scheme, so an
unauthenticated API call is rejected with `401`. A host-chosen `DefaultScheme` always wins.

## Development / demo defaults

The checked-in `hosts/src/Elsa.Workbench.Host/shells.json` enables the stack with `IsDevelopmentOrDemo: true`, which is
intended **only** for local development and demos:

```jsonc
"FoundationIdentityApi": {},
"FoundationIdentityAspNetCoreIdentity": {},
"FoundationIdentityAspNetCoreIdentityEntityFrameworkCore": {
  "IsDevelopmentOrDemo": true,
  "SeedAdminUserName": "admin",
  "SeedAdminPassword": "Password123!",
  "SeedAdminEmail": "admin@elsa.local",
  "SeedAdminRoleName": "administrator"
},
"FoundationIdentityOpenIddict": { "IsDevelopmentOrDemo": true }
```

Under `IsDevelopmentOrDemo`:

- **Identity stores use the configured EF Core provider** — with the default Workbench SQLite provider, users,
  roles, external identities, and tenant memberships survive a restart.
- **Signing/encryption keys are ephemeral per process** — issued tokens do not survive a restart.
- **An admin account is seeded** from the `SeedAdmin*` settings above — the committed dev defaults are
  username `admin`, password `Password123!` (startup logs the sign-in route and username, never the password). There are no credential
  constants in code; the values come entirely from configuration. The administrator role is granted the
  all-access permission (`*`), so it can reach every `ConfigurePermissions()`-secured endpoint.

Permissions are named `{resource}:{verb}`, as in Elsa 3.9 (`identity/users:manage`, `workflows/runtime:read`), and a
trailing `*` grants a whole subtree (`workflows/*:read`). At startup the host logs one warning for each role grant that
matches no registered permission, naming the role and the grant; such a grant authorizes nothing. See
[Elsa 3.9 to Elsa 4 permission mapping](elsa3-permission-mapping.md) for the rules and the Elsa 3.9 names.
- **The sign-in cookie relaxes to `SameAsRequest`** so a plain-HTTP `localhost` host can establish a session.

## Configuration surface (production)

Set these on the relevant feature in `shells.json` (or via any configuration provider — environment variables,
etc.). Secrets should come from a secret store, not source control.

### `FoundationIdentityAspNetCoreIdentity`

| Setting | Default | Notes |
|---|---|---|
| `PasswordSignIn` | `true` | `false` turns off sign-in with a user name and password, so everyone signs in through an external provider with an account of their own. Users who are signed in stay signed in. |
| `MinimumPasswordLength` | `6` | From 6 to 128. Counts for new and changed passwords, existing ones keep working, also that of the seeded administrator. |
| `SessionLifetime` | `08:00:00` | How long a session lasts at most, from one minute to thirty days. |

Test the external sign-in with an administrator before you turn passwords off. The host logs a warning at its start when
passwords are off and no other sign-in method is configured completely. It doesn't contact the provider, so no warning
doesn't prove that sign-in works. If nobody can sign in any more, set `PasswordSignIn` to `true` and restart: the accounts
and their passwords are still there.

Without passwords, a local account no longer counts as a way back in. So Studio refuses to turn off, replace or remove the
last connection through which an administrator signed in recently, see [recovery](#optional-managed-external-connections).

The host does not become ready when it can't read a value; `/health/ready` gives the reason. An app that calls
`AddFoundationAspNetCoreIdentity` sets the same in code, with `Enabled` and `MinimumPasswordLength` of `AspNetCoreIdentityOptions`. A setting wins over code.

### `FoundationIdentityAspNetCoreIdentityEntityFrameworkCore`

| Setting | Meaning | Production requirement |
|---|---|---|
| `IsDevelopmentOrDemo` | Enables development/demo seeding and the relaxed local cookie posture. | **`false`.** |
| `SeedAdminUserName` | Username of an administrator to provision at startup. | Optional. Requires `SeedAdminPassword`. |
| `SeedAdminPassword` | Password for the seeded administrator. | **Supply via a secret** (user-secrets / environment variable), never committed. |
| `SeedAdminEmail` | Email for the seeded administrator. | Optional; defaults to `<username>@elsa.local`. |
| `SeedAdminRoleName` | Role granted to the seeded administrator. | Optional; defaults to `administrator`. |
| `Roles` | Roles that the settings own, see [Roles in the settings](#roles-in-the-settings). | Optional. Use the same list on every node. |

The EF Core module owns the identity tables and their migrations; set its `Provider` and `ConnectionString`
(or let it use the host's `Elsa:Persistence:EntityFramework:Provider` and `ConnectionStrings:Elsa`) to configure the storage
connection. The seed account
is defined **entirely by the `SeedAdmin*` settings** on both the dev/demo and production
paths — there are no credential constants in code. The committed `admin` / `Password123!` values apply only
under `IsDevelopmentOrDemo`. In production, either provision users through your own onboarding, or seed a first
administrator by setting `SeedAdminUserName` and supplying `SeedAdminPassword` from a secret store (its password
is never written to the log; the username xor password half-configured is a startup error).

#### Roles in the settings

Each role has a `Name`, its `Permissions` and an optional `Description`:

```json
"FoundationIdentityAspNetCoreIdentityEntityFrameworkCore": {
  "Roles": [
    {
      "Name": "investigator",
      "Permissions": [ "api-capabilities:read", "workflows/runtime:read", "workflows/activity-executions:inspect" ]
    }
  ]
}
```

At each start the host gives the stored role exactly these permissions. Its id is `configured-` and the name in lower case,
here `configured-investigator`. Use that id where a setting asks for a role, such as `DefaultRoleIds` of an external
connection.

- **A role that is removed from the settings** stops granting access at the next start. Users keep the empty role, and get
  the access back when the role returns. So remove its id from `DefaultRoleIds` too.
- **A role that loses permissions** ends the sessions and tokens of the users who have it, so they sign in again with the
  new permissions.
- The host doesn't start with a role without permissions, a misspelled setting, or a name that another role has. The
  administrator can't get a role that is or was in this list.
- Keep the list in one place. .NET merges lists from several files or environment variables by position, not by name.

### `FoundationIdentityOpenIddict`

| Setting | Meaning | Production requirement |
|---|---|---|
| `IsDevelopmentOrDemo` | In-memory token store (per node, lost when the host stops, whatever `Provider` says) + ephemeral keys. | **`false`.** |
| `Issuer` | Logical issuer URI written into (and required from) first-party access tokens. | Set to a stable absolute URI, e.g. `https://elsa.example.com/`. |
| `SigningKey` | Base64-encoded **PKCS#8 RSA private key** of at least 2048 bits, used to sign access tokens (RS256). Falls back to `FoundationIdentityOptions.SigningKey`. | **Required.** See generation command below. |
| `EncryptionKey` | Key material for OpenIddict's encryption credentials. Defaults to a key derived (domain-separated) from `SigningKey`. | Recommended: set a **distinct** value from `SigningKey`. |
| `Provider` | The database engine under the token store: `Sqlite` (the default when unset), `SqlServer` or `PostgreSql`. Any other value, `MySql` included, fails the host's start, see [Where the token store lives](#where-the-token-store-lives). **Ignored under `IsDevelopmentOrDemo`**, whose token store is in memory and per node (the host warns at start when both are set). | **Not `Sqlite` when more than one node serves requests.** |
| `ConnectionString` | Connection string for the OpenIddict token store, in the syntax of `Provider`. Without one, `Sqlite` uses its own file (`identity.db`) and another engine uses `ConnectionStrings:Elsa`, the connection every Elsa EF module shares. | Optional for one node; set for a dedicated token DB. |
| `Prune:Enabled` | Whether this node prunes the token store. Defaults to `true`. | Leave on, see [Pruning the token store](#pruning-the-token-store). |
| `Prune:Interval` | The time between prunes, a `TimeSpan`. Defaults to `01:00:00`. The first prune runs when the host starts. | Optional. |
| `Prune:MinimumAge` | Only entries created longer ago than this are pruned, a `TimeSpan`. Defaults to `14.00:00:00`. | Optional. |
| `Prune:Timeout` | How long one prune call (the tokens', then the authorizations') may take before it is cancelled and left for the next interval, a `TimeSpan`. Defaults to `00:10:00`. | Optional. |

`Elsa.Foundation.Identity.OpenIddict` contains only provider-neutral OpenIddict behavior. It no longer references
EF Core, and the former `configureDbContext` parameter on `AddFoundationIdentityOpenIddict` has been removed.
Hosts must register an OpenIddict vendor store explicitly before composing the feature. The opt-in
`Elsa.Foundation.Identity.OpenIddict.EntityFrameworkCore` package is Elsa's EF Core store, built on `OpenIddict.EntityFrameworkCore`; a
host composes it once on its root container with `services.AddOpenIddictEntityFrameworkCoreStore(configuration)`, as Workbench does.
In `Elsa.Foundation.Host`, set `Elsa:Identity:OpenIddict:EntityFrameworkCore:Enabled` to `true` to register the store
before shell activation. Set `Elsa:Authentication:Enabled` to `true` to use the active shell's authentication and
authorization providers for requests. The server Essentials profile enables both settings.

Another host may select a different vendor provider instead.

#### Where the token store lives

Every access token and every refresh token the server issues is a row in the token store, and validating an access token reads
its row (token-entry validation is on). A bearer token issued by one node is therefore only valid on another node if both read
**the same store**. **A deployment of more than one node needs a shared store:** set `Provider` to `SqlServer` or `PostgreSql`
and point every node at one database. The default, a SQLite file, is for one node, or for nodes that share one file, and the demo store
(`IsDevelopmentOrDemo`) is in memory and per node, so it is for one node too.

The store moves off SQLite only when `Provider` is set, so an existing store never moves silently. When `Provider` is not set and
the default shell's EF consumers are on another engine, the host warns once it has started that the token store is still a
per-node SQLite file, and names the setting to change (or, when that engine is MySQL, says the store needs a SQL Server or
PostgreSQL database to be shared). The engine is the one the platform resolves for those consumers: the root
`Elsa:Persistence:DefaultResource`, the shell's own default resource, a feature's `Bindings` entry, a feature's own `Provider`
setting, or the host's `Elsa:Persistence:EntityFramework:Provider`. The warning reads the default shell's consumers at the host's start only; a consumer a shell enables later, or a setting
changed after the start, is not seen.

A node also needs the **same Data Protection keys** as the others, so a token or cookie one node protects the others can read. That
is a separate, shared key ring that the token store does not provide: see [Data Protection key ring](#data-protection-key-ring). A multi-node
deployment needs both the shared store and the shared keys.

The store follows the platform's provider conventions: the engine names are the ones every Elsa EF module takes, and without a
`ConnectionString` another engine uses `ConnectionStrings:Elsa`. The shared persistence resource (`Elsa:Persistence`) does not
select the token store, which is host-owned. Its migrations do follow the host-wide policy. On SQL Server and PostgreSQL the
tables and the migrations history table (`__EFMigrationsHistory_OpenIddict`) are both in the `Identity` schema, whatever
schema the host names for the other modules. MySQL is not supported: OpenIddict's prune deletes through a subquery with a
limit, which MySQL refuses and its provider does not rewrite, so a MySQL store could never be pruned.

#### Pruning the token store

Nothing else deletes a token or an authorization, so the EF store package prunes the store, calling OpenIddict's own `PruneAsync` on the token
manager and then the authorization manager. It removes tokens that are expired, redeemed or revoked, or whose authorization is no
longer valid, and authorizations that are not valid or are ad hoc with no token left; a token that is still valid is never
removed. An entry is only pruned once it is older than `Prune:MinimumAge`, so a redeemed refresh token stays long enough to be
recognised if it is presented again.

The prune runs as a hosted service on **every node**, on the `Prune:Interval`, and the first runs when the node starts. It is not
claimed by one node, because a prune is idempotent: what one node has deleted another finds already gone, and a prune that fails
(a store not migrated yet, a sibling's delete in the way) is logged and tried again on the next interval, never thrown into the
host. It is a root hosted service and not an `IRecurringTask` because the token store is host-owned and registered once for the
process, while a recurring task belongs to a shell's Tasks feature, would run once per shell that enables it, and would not run in a
host that does not. Each prune call runs under `Prune:Timeout`, so a call that hangs is cancelled and cannot hold the node's later
prunes.

The development and demo store (`IsDevelopmentOrDemo`) is EF Core's in-memory one, which cannot delete in bulk, so OpenIddict's
prune cannot run on it. There the service logs one Information line at start and does not prune; the store is discarded when the
host stops, so nothing builds up.

Generate a signing key:

```bash
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 | openssl pkcs8 -topk8 -nocrypt -outform DER | base64
```

Pipe through `openssl pkcs8 -topk8`: `genpkey -outform DER` on its own writes a PKCS#1 key, which the host
rejects. (The same command appears in the errors `ConfigureOpenIddictServerOptions` throws for a malformed or short
key.) Outside `IsDevelopmentOrDemo`, a missing or malformed signing key, or an RSA key under 2048 bits, fails with a
clear error when the OpenIddict
server options are built. The feature builds them at startup, so the error fails shell activation (in Workbench,
`/health/ready` reports `503 shell_activation_failed`) rather than the first request that authenticates. An
`Issuer` that `System.Uri` cannot parse as absolute fails activation the same way, in any mode, with a
`UriFormatException`.

### `FoundationIdentityOidc`

Only for an external IdP. Its settings are `Authority`, `ClientId`, `ClientSecret` (secret; supply it from a
secret store), `RequireHttpsMetadata` and `IsDefault`. With no `ClientId` the interactive sign-in handler is not
registered and the provider only validates bearer tokens. For what each setting means and per-IdP recipes, see
[authentication-architecture §8](authentication-architecture.md#8-per-idp-recipes-for-the-oidc-module).

### `FoundationIdentityAbstractions`

| Setting | Default | Notes |
|---|---|---|
| `AuthorizationPolicies` | none | Named ASP.NET Core authorization policies for HTTP endpoints. Each has a `Name`, and the `Roles` or `Claims` that a caller needs. See [protect HTTP endpoints](../../website/docs/essentials/protect-http-endpoints.md#policies-in-the-settings-of-the-host). |

### `FoundationIdentityOptions` (shared, bound from the `Elsa:Identity` section if you surface it)

| Setting | Default | Notes |
|---|---|---|
| `SigningKey` | — | Fallback signing key material for the OpenIddict server. |

### Cookie / session hardening

The sign-in cookie is `HttpOnly`, `SameSite=Lax`, sliding-expiration, and — outside `IsDevelopmentOrDemo` —
`SecurePolicy=Always` (HTTPS-only). Serve the server over HTTPS in production or the session cookie will be
dropped by the browser.

### CSRF

The backend-served login page (`GET /_elsa/identity/login`) embeds an antiforgery token and sets the paired
cookie; the login `POST` validates it for the HTML-form flow. JSON API callers are unaffected. No configuration
is required.

### Data Protection key ring

The sign-in cookie, the antiforgery tokens, the sessions of an external identity provider and the continuation tokens of
paged run history are protected with ASP.NET Core Data Protection, whose key ring is the host's:
`Elsa.Workbench` and `Elsa.Foundation.Host` compose it once on the host container with
`AddConfiguredDataProtection(configuration)` (`Elsa.Foundation.DataProtection`), and every shell reads the host's key store.
Its application name is configured, `Elsa` by default, never derived from the host's content root, so the hosts of one
deployment still read each other's payloads when they share a key ring, wherever each is installed.

| Setting (under `Elsa:DataProtection`) | Default | Notes |
|---|---|---|
| `ApplicationName` | `Elsa` | The name every protected payload is bound to. Give every host of one deployment the same name, and each deployment that must not read another's payloads a name of its own; see below. |
| `EntityFrameworkCore:Enabled` | `false` | Keeps the key ring in the platform database, in the `DataProtection.Keys` EF module's `elsa_data_protection_keys` table, so every host on that database shares it and a recreated host keeps it. `false` leaves it where ASP.NET Core keeps it by default, on this machine. |
| `EntityFrameworkCore:Provider` | `Elsa:Persistence:EntityFramework:Provider`, else `Sqlite` | `Sqlite`, `SqlServer`, `PostgreSql` or `MySql`. SQLite serves several processes on one machine only. |
| `EntityFrameworkCore:ConnectionString`, `ConnectionName` | `ConnectionStrings:Elsa` | As for every other EF module. `Schema` and `Pooling` are accepted too. |
| `Certificate:Path`, `Certificate:Password` | — | A PKCS#12 certificate with its private key, the same on every host, that encrypts every key at rest. A relative path is read from the content root. |

- **The application name is the boundary between deployments.** The key table records no application, and ASP.NET
  Core's default key directory is shared by every application one user runs on a machine. Deployments that share a key
  store, a database or a machine and use the same name read each other's sign-in cookies and antiforgery tokens: two
  Elsa deployments on one machine, both left at `Elsa` without the key store, now do, where each used to be isolated by
  its content root. A deployment that must not share keys with another gets its own `ApplicationName`, its own key
  store (its own database or `EntityFrameworkCore:Schema`), or both.
- **Clustered hosts share it.** A host that enables durable cluster membership but keeps its key ring to itself logs a
  warning as it starts, naming `Elsa:DataProtection:EntityFrameworkCore:Enabled`: behind a load balancer without sticky
  sessions, a cookie, antiforgery token or continuation token issued by one host is refused by the next. It is a
  warning rather than a refusal because only the shells that protect something need it.
- **Keys are encrypted at rest only with a certificate.** Without one, each key's secret is stored as written, and
  whoever can read the table can forge a sign-in; the host warns about that every time it starts. DPAPI is not used,
  because it ties the keys to one machine, which defeats sharing them.
- **Misconfiguration is refused at startup, naming the key**: settings under `EntityFrameworkCore` without `Enabled`, a
  value that does not parse, a certificate without the key store, and a certificate that cannot be loaded or holds no
  private key.
- **Migrations.** The key table belongs to an EF module the host composes itself, as it does cluster membership: under
  `AutoMigrate` the host creates it as it starts, and under `Validate` it isn't ready until
  `dotnet elsa persistence apply --modules DataProtection.Keys` has.
- **The first upgrade signs everyone out once.** Hosts upgraded from a build that named the application after its
  content root issued their cookies and antiforgery tokens under that name, so those are refused after the upgrade:
  every user signs in again, and a form open across the upgrade is posted again. Changing `ApplicationName` later has
  the same effect.

`foundation/DataProtection/src/EntityFrameworkCore/EXTENSION_POINTS.md` is the reference; Docker deployments
are covered in [Docker: Data Protection keys](../docker.md#data-protection-keys).

### No API kill-switch

The former `ApiSecurity.AllowAnonymous` setting has been removed, and no configuration disables authentication for a
shell's API routes. Workflow-defined HTTP endpoints are anonymous unless their `HttpEndpoint` activity sets
`Authorize` or a `Policy`; see [Security posture](authentication-architecture.md#7-security-posture).

## Same-origin hosting

The Studio client requests `{shell-origin}/_elsa/identity/token` with `credentials: include`, so host the SPA
same-origin as the server for the session cookie to flow. Cross-origin setups require CORS plus
`SameSite=None; Secure` cookies — avoid unless necessary.

## Production go-live checklist

1. `FoundationIdentityAspNetCoreIdentityEntityFrameworkCore.IsDevelopmentOrDemo = false` and configure its
   relational `Provider` and connection.
2. `FoundationIdentityOpenIddict.IsDevelopmentOrDemo = false`.
3. `FoundationIdentityOpenIddict.SigningKey` = base64 PKCS#8 RSA private key (generated with the command above),
   sourced from a secret store.
4. `FoundationIdentityOpenIddict.EncryptionKey` = a distinct base64/secret value (recommended).
5. `FoundationIdentityOpenIddict.Issuer` = your stable absolute issuer URI.
6. If you compose `FoundationIdentityOidc`, keep its `RequireHttpsMetadata` setting at the default `true` so the
   upstream IdP's metadata must be HTTPS, and supply `ClientSecret` from a secret store. Either way, serve the
   server over **HTTPS** (so the `SecurePolicy=Always` session cookie is accepted).
7. Provision real user accounts — either through your own onboarding, or by setting `SeedAdminUserName` with a
   secret `SeedAdminPassword` (the committed dev `admin`/`Password123!` values apply only under `IsDevelopmentOrDemo`).
8. Remove any leftover `ApiSecurity` entry from shell feature lists: the feature no longer exists, and CShells
   logs a warning listing the unknown feature names.
9. Host the Studio SPA same-origin, and set `Studio:Auth:Enabled=true`.
10. **Choose the token store, and apply its migrations.** For more than one node, select a shared engine (`Provider`:
    `SqlServer` or `PostgreSql`) and the one database every node reads (see [Where the token store
    lives](#where-the-token-store-lives)). The store is the EF module `Identity.OpenIddict` and follows the host's
    migration policy. Under `Validate`, apply its migrations before the nodes start. `dotnet elsa persistence apply
    --all` includes it when it shares the main database; `--from-host` doesn't, because no feature names it. A store
    with its own database, the default SQLite file included, needs its own run:

    ```bash
    dotnet elsa persistence apply --host "<host directory>" --modules Identity.OpenIddict \
      --provider PostgreSql --connection-env ELSA_EF_CONNECTION
    ```

    The nodes' database account then needs no right to create tables. On PostgreSQL, `USAGE` on the schema `Identity` and
    the rights to read and write its rows are enough.

    The Elsa IAM schema is owned by `IdentityIamEntityFrameworkCore` and migrates separately from the
    OpenIddict vendor context.
11. **Share and encrypt the Data Protection key ring.** Set `Elsa:DataProtection:EntityFrameworkCore:Enabled=true` and
    give every host the same `Elsa:DataProtection:Certificate`, so a recreated or second host keeps every session (see
    [Data Protection key ring](#data-protection-key-ring)).
12. **Keep the audit log.** Set `Logging:LogLevel:Elsa.Audit` to `Information` and collect that category, see
    [audit events](audit-events.md).

If the signing key is missing, malformed, or under 2048 bits outside `IsDevelopmentOrDemo`, startup fails (shell activation, for a
shell host) with an error that says how to fix it (see the `SigningKey` note above). The encryption key falls back to
the signing key, so it cannot be missing on its own. A missing key never silently degrades to an insecure default.

`IsDevelopmentOrDemo` is also **safe by construction**: if it is left `true` while the host runs in any
environment other than `Development` (e.g. the unedited default deployed to Production), the host **hard-fails
at startup** with an actionable message rather than silently booting the insecure posture (ephemeral keys +
the administrator seeded from the committed dev credentials). There is no insecure escape hatch in production — set
`IsDevelopmentOrDemo = false` (and configure real keys) for any non-Development deployment.

### Environment overlays override `shells.json`

`Elsa.Workbench` layers `shells.{Environment}.json` **on top of** `shells.json` (see `Program.cs`), and the
shipped `shells.Production.json` resets `IsDevelopmentOrDemo` to `false` for both identity features. In a
container the default environment is `Production`, so editing (or mounting) `shells.json` with
`"IsDevelopmentOrDemo": true` has **no effect** — the overlay wins, the flag is `false`, and with no signing
key configured the default shell fails activation with the
"No signing key is configured for the OpenIddict identity module" error. (The overlay also blanks the seed admin
password; if that is missing too, activation fails on it first.) This is why the same image behaves
differently under `ASPNETCORE_ENVIRONMENT=Development` (no `shells.Development.json` exists, so the
`shells.json` value survives — and the Development environment also satisfies the startup guard above). For a
non-Development demo host, don't chase the flag: configure a real `SigningKey` per the go-live checklist. For
a throwaway local demo, run the container with `ASPNETCORE_ENVIRONMENT=Development`.


## Optional managed external connections

For deployment-baseline/explicit-override connection settings, Secrets references and programmable provisioning,
use the [managed Identity module](../../modules/Identity/src/ExternalAuthentication/Elsa.Foundation.Identity.ExternalAuthentication/README.md).
Its optional [HTTP API](../../modules/Identity/src/ExternalAuthentication/Api/README.md) documents the
feature composition, trusted public callback base, existing themed chooser, correlation/antiforgery protocol and
administrator preview. Its artifact store and Data Protection keys must be shared for the corresponding deployment
mode. The reference Workbench registers the optional `FoundationIdentityExternalAuthentication`,
`FoundationIdentityExternalAuthenticationApi`, `FoundationIdentityExternalOidc`,
`FoundationIdentityExternalOidcTokenFile` and
`FoundationIdentityExternalAuthenticationEntityFrameworkCore` assemblies. Enable the desired features explicitly
in shell configuration and configure their IAM, Secrets, persistence and public callback settings as documented
by the owning API; registration alone does not enable managed sign-in.

### Sign-in without a client secret

The host can prove itself to the provider with a token that its platform keeps up to date, such as the workload identity of
AKS. This is the optional feature `FoundationIdentityExternalOidcTokenFile`; its
[README](../../modules/Identity/src/ExternalAuthentication/TokenFile/README.md) describes the setup and how to replace it.

### Roles from the identity provider

Without configuration, the roles and groups of the identity provider mean nothing to Elsa: everyone has the roles saved
on their Elsa user. With `RoleMappings` a claim of the provider brings an Elsa role for one session. This works with every
OpenID Connect provider that puts the claim at the top level of the ID token. A nested claim, such as `realm_access.roles` of
Keycloak, first needs a mapper at the provider.

```json
"FoundationIdentityExternalAuthentication": {
  "RoleMappings": [
    { "Connection": "company", "ClaimType": "roles", "Value": "Elsa.Investigator", "RoleId": "configured-investigator" }
  ],
  "MappedSessionLifetime": "00:30:00"
}
```

| Setting | Default | Meaning |
|---|---|---|
| `RoleMappings` | empty | `Connection` is the key of a connection under `Connections` in the settings of the host. `ClaimType` and `Value` must match the claim exactly. `RoleId` is an existing role, for example one [declared in the settings](#roles-in-the-settings), and has to be in `AllowedRoleIds` when that is set. |
| `MappedSessionLifetime` | `00:30:00` | The longest session through a connection with role mappings, for everyone who uses that connection (1 minute to 1 day). A shorter `SessionLifetime` still wins. |

- The roles come on top of those saved on the user, and nothing is saved. When the provider takes a role back, it is gone
  at the next sign-in, so after `MappedSessionLifetime` at the latest. The same goes for a change of the mapping, and for
  permissions you take from the role. One exception: a live log or trace view that is open when the session ends keeps
  receiving until it is closed, as with every session.
- The connection must come from the settings of the host. If a connection saved in Studio replaces it, the mappings don't
  count, because whoever manages connections could otherwise point it at a provider of their own.
- A sign-in still needs a user: use the `jit` admission without default roles to create one that has no rights of its own.
- Some places look at saved roles only: managing connections, linking accounts, the list of external users and their
  sessions, the check that an administrator can still sign in, and decisions inside a workflow. Keep at least one
  administrator with a saved role.
- A preview in Studio shows the saved roles, not the mapped ones.
- With Microsoft Entra ID, use app roles (`roles`). It leaves the `groups` claim out for people in many groups.
- To decide in code instead, register your own `IExternalSessionRoleResolver` before the feature.

Recovery and session limits:

- An external sign-in path counts as administrator recovery only if a normal administrator sign-in through it succeeded within `RecoveryEvidenceLifetime` (default 1 day, allowed 1 minute to 30 days).
- The local-account recovery scan reads at most `RecoveryScanLimit` accounts (default 1000, allowed 1 to 10000).
- A durable session lasts `SessionLifetime` (ASP.NET Core Identity options, default 8 hours, allowed 1 minute to 30 days). Outside that range sign-in returns nothing.

Durable selected-session and exact-link validation applies across ordinary cookies, access and refresh tokens.
The [qualification runners](../../tools/identity/ExternalAuthentication.Probe/README.md) distinguish controlled
provider, Keycloak, full studio/reference Workbench and separate-process native SQLite/PostgreSQL evidence.
Managed and deployment-only backend modes share their configured Data Protection ring/application name and
first-party signing key across nodes; the SQLite profile runs on one machine. See the
[profile evidence](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/1212-external-authentication/evidence.md) for historical modes and limits; the prepared split has no current-source qualification.
Receipts for one configuration do not establish another deployment mode.
