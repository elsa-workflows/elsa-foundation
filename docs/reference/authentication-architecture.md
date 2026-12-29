# Authentication architecture (integrator guide)

> **Audience:** developers embedding or hosting Elsa Foundation ("Elsa integrators") who need to
> decide how to compose authentication for their deployment.
> **Purpose:** explain *how auth works* and *which modules you enable* for each scenario — the
> canonical composition guide.
> **Knowledge role:** worked reference. For the operator-facing settings, keys, and go-live
> checklist see [`identity-configuration.md`](identity-configuration.md); this guide complements it
> and does not repeat it. Canonical short definitions live in [`../glossary/elsa.md`](../glossary/elsa.md).

Elsa Foundation ships a complete first-party identity stack out of the box: enable the default
shell and you get local users, roles, a login page, a seeded dev admin, and real bearer-token
issuance for the Studio SPA — no external identity provider required. This guide explains the
architecture behind that, and how to re-compose it when your deployment is different (an enterprise
IdP, a custom token issuer, or a mix).

---

## 1. Two planes: IAM domain vs auth protocol

Authentication in Elsa Foundation is split into two planes that deliberately never bleed into each
other. Keeping them separate is what lets you swap one without disturbing the other.

**The IAM domain plane — *who users are*.** Users, roles, permissions, tenant memberships, external
identity links, and the projection of all of that into a normalized `ClaimsPrincipal`. This plane
owns identity *state* and the permission model. It does not know or care how a principal proved who
they are.

**The auth protocol plane — *how principals authenticate and tokens flow*.** Cookie sign-in, OIDC
redirects, JWT minting, bearer validation, scheme selection. This plane turns a login into a
session and a session into a validated request. It does not own users or permission semantics — it
consumes and produces claims.

The seam between them lives in **`Identity/Core`**, which defines the contracts both planes speak. The
always-on `FoundationIdentityAbstractions` feature, in the domain-root `Elsa.Foundation.Identity` project,
registers their default implementations:

| Contract | Plane | Role |
|---|---|---|
| `ITokenService` | protocol | Issue / refresh / validate / revoke access tokens, and revoke all of a subject's tokens at sign-out. The seam behind which "how tokens are minted" is swappable. |
| `IAuthSessionService` | protocol | Project the current `ClaimsPrincipal` into an `AuthSession` (status, subject, roles, permissions, freshness). |
| `IAuthenticationProviderModule` / `IAuthenticationProviderResolver` | protocol | Each auth provider (local, OIDC, …) describes itself (id, kind, challenge metadata) so the API can enumerate providers. |
| `IPrincipalFactory` | seam | Project an admitted canonical Elsa user from saved IAM authority without provisioning or importing upstream claims. |
| `IClaimsNormalizer` / `IClaimMappingRule` | IAM | Map raw provider claims (roles, group memberships) into Elsa `elsa.identity.role` / `elsa.identity.permission` claims. |
| `IPermissionCatalog` / `IPermissionEvaluator` / `IPermissionAuthorizationService` | IAM | The permission model: catalog, `{resource}:{verb}` matching, and canonical policy or request-internal evaluation. |
| `IUserStore` / `IRoleStore` / `IExternalIdentityStore` / `ITenantMembershipStore` | IAM | User/role/link/tenant persistence. |

Because these contracts are provider-agnostic, first-party routes use `RequirePermission(...)`,
`RequireAnyPermission(...)`, or `RequireAllPermissions(...)`, which all reach one Foundation Identity evaluator and
resource-handler pipeline.

The provider plane must put a *trusted normalized principal* onto the request. Normalization strips
incoming Elsa-internal claims, applies only mapping rules for the current tenant/provider, and then
emits exactly one `elsa.identity.normalized = v1` marker. A marker alone is insufficient: its
identity's exact runtime `AuthenticationType` must also be registered in
`FoundationIdentityOptions.NormalizedAuthenticationTypes` (ordinal comparison). Permission
authorization selects exactly one matching identity and passes only that identity to grant sources;
zero or multiple matches are challenged so tenants/providers cannot be unioned accidentally.

`elsa.identity.user_id` (`IdentityClaimTypes.UserId`) is an internal claim too: normalization strips any incoming
copy, and only the ASP.NET Core Identity claims projector re-emits it, carrying the Elsa user ID. Consumers that bind a
durable actor (for example human review decisions) prefer it and fall back to `NameIdentifier`/`sub`, which the
OpenIddict tokens already set to the Elsa user ID, so other token factories need not emit it.

The built-in trusted runtime types are `Elsa.Foundation.Identity` for the normalized external
principal factory, the ASP.NET Core Identity cookie scheme for reconstructed cookie requests, and
the OpenIddict validation scheme for validated bearer requests. OpenIddict's token-construction
identity type (`openiddict`) is deliberately not trusted as an endpoint identity. Custom adapters
call `AddNormalizedAuthenticationType(...)` only after implementing the same strip-map-mark rule.

Permissions are named `{resource}:{verb}`, Elsa 3.9's shape: `:` separates the resource from the verb, `/`
separates a parent resource from a child (`workflows/runtime`), and `-` joins words inside one segment
(`activity-executions`). Permissions are compared as Unicode NFC plus invariant uppercase using ordinal equality.
A grant's trailing `*` resource segment covers the named resource and every resource beneath it
(`identity/*:read`), a `*` verb covers every verb, and a bare `*` grant is the superuser, while requesting `*` itself
requires that explicit grant. `manage` satisfies `read` on the same resource; the catalog carries no other
implication. A grant that matches no registered permission authorizes nothing, and a host that stores roles warns
about each such role grant at startup. The full rules, the Elsa 4 vocabulary and the Elsa 3.9 mapping are in
[Elsa 3.9 to Elsa 4 permission mapping](elsa3-permission-mapping.md).
For a member, resource denial vetoes resource grant and the general evaluator; the evaluator runs
only after every resource source abstains. Exceptions, timeouts, and HTTP request cancellation
propagate as operational failures rather than becoming `403`.

---

## 2. Module taxonomy

The stack is a set of composable CShells features. You enable them per shell in `shells.json`.

| Feature (shells.json key) | Assembly | What it is | Plane |
|---|---|---|---|
| `FoundationIdentityAbstractions` | `Elsa.Foundation.Identity` | Default implementations of the `…Identity.Core` contracts: permission catalog, claims normalizer, provider resolver. **Always on** (every other identity feature registers it). | seam |
| `FoundationIdentityAspNetCoreIdentity` | `…Identity.AspNetCoreIdentity` | The provider-neutral IAM domain: contracts, user/role managers, the Elsa principal factory, the first-party sign-in service, the local provider module, and antiforgery. | IAM |
| `FoundationIdentityAspNetCoreIdentityEntityFrameworkCore` | `…AspNetCoreIdentity.EntityFrameworkCore` | The first-party durable EF Core user/role store, ASP.NET Core Identity core (`SignInManager`, token providers), the **cookie sign-in scheme**, the **backend login page**, and configured admin seeding. | IAM / protocol |
| `FoundationIdentityOpenIddict` | `…Identity.OpenIddict` | **Be your own IdP:** first-party JWT issuance (`ITokenService` over the OpenIddict pipeline) + local bearer validation, plus the composite scheme selector. | protocol |
| `FoundationIdentityOidc` | `…Identity.Oidc` | **Trust an external IdP:** the external OIDC provider module + ASP.NET Core `OpenIdConnect` / `JwtBearer` handler configuration (Keycloak, Entra, Auth0, …). | protocol |
| `FoundationIdentityApi` | `…Identity.Api` | The `/_elsa/identity/*` HTTP surface (see §6) including the `GET /_elsa/identity/token` cookie→bearer exchange and shared Foundation policy enforcement. | protocol |
| `IdentityIamEntityFrameworkCore` | `…Identity.Persistence.EntityFrameworkCore` | Lower-level durable substrate: replaces the in-memory IAM stores with EF Core-backed ones (users/roles/external identities/tenant memberships). The ASP.NET Core Identity EF feature composes this with the framework services. | IAM |

> **Note on ASP.NET Core Identity split.** The domain half (`FoundationIdentityAspNetCoreIdentity`)
> is provider-neutral and store-agnostic; the first-party EF Core integration
> (`FoundationIdentityAspNetCoreIdentityEntityFrameworkCore`) adds the durable store, `SignInManager` cookie scheme,
> login page, and seeding. In practice you enable both together — the default shell does.

---

## 3. Server vs client: OpenIddict is NOT how you integrate Keycloak/Entra/Auth0

This is the distinction integrators most often get wrong, so it is worth stating flatly:

- **`FoundationIdentityOpenIddict` makes Elsa an *identity provider* (a server).** It *mints* and
  *validates* first-party tokens. Elsa is the issuer.
- **`FoundationIdentityOidc` makes Elsa a *relying party* (a client) of *someone else's* IdP.** It
  redirects users to an upstream authority and validates that authority's tokens. Elsa trusts an
  external issuer.

> **If you are integrating Keycloak, Microsoft Entra ID, Auth0, Okta, or any other external OpenID
> Connect provider, you use the `FoundationIdentityOidc` module — NOT `FoundationIdentityOpenIddict`.**
> OpenIddict here is the *first-party* issuer for the out-of-the-box, self-hosted deployment. The two
> can coexist (external humans + first-party tokens — see §5d), but they answer opposite questions.

```mermaid
flowchart LR
    subgraph SelfHosted["FoundationIdentityOpenIddict — Elsa is the IdP"]
        U1[User] --> LP[Backend login page] --> OI[OpenIddict mints JWT]
    end
    subgraph External["FoundationIdentityOidc — Elsa is a relying party"]
        U2[User] --> IdP[Keycloak / Entra / Auth0] --> JB[Elsa validates the IdP's JWT]
    end
```

---

## 4. Cookies vs JWTs, and the bridge between them

Two token shapes are in play, owned by two different modules:

- **ASP.NET Core Identity does *cookie* sign-in.** `SignInManager` validates a password and issues an
  `HttpOnly` session cookie on the `Elsa.Identity.Cookie` scheme. It has **no JWT issuer** — a cookie
  is a browser session, not a bearer credential an API client can carry.
- **OpenIddict mints and validates the *JWTs*.** `OpenIddictTokenService` (the `ITokenService`
  implementation) issues an RS256-signed, readable (`at+jwt`, non-encrypted) access token carrying
  `sub`, `elsa.identity.tenant_id`, `elsa.identity.provider`, and `elsa.identity.permission` claims,
  plus an opaque single-use refresh token. Both are backed by OpenIddict token-store entries so they
  can be revoked and rotated. Validation runs the full local pipeline (signature, issuer, lifetime,
  token-entry status and the user's current status, so revoking a token or disabling a user is immediate).

The **cookie→bearer exchange** bridges them. `GET /_elsa/identity/token` runs under the *interactive*
schemes (cookie / external-OIDC), reads the already-authenticated principal, and calls
`ITokenService.IssueAsync` to mint a bearer for it:

```mermaid
sequenceDiagram
    participant SPA as Studio SPA (same origin)
    participant Cookie as Cookie scheme (ASP.NET Core Identity)
    participant Token as GET /_elsa/identity/token
    participant OI as OpenIddict (ITokenService)
    SPA->>Cookie: (has session cookie)
    SPA->>Token: GET /_elsa/identity/token (credentials: include)
    Token->>Token: read cookie principal (sub, tenant, permissions)
    Token->>OI: IssueAsync(subject, tenant, permissions)
    OI-->>Token: { accessToken (JWT), expiresAt, refreshToken }
    Token-->>SPA: 200 { accessToken, expiresAt }
    Note over SPA: anonymous caller → clean 401 → "no token"
```

The exchange is authorization-code-less and first-party by design: no `/connect/token` grant is
mounted (OpenIddict's server is registered with only a custom flow marker,
`urn:elsa:identity:first-party`, to satisfy its "at least one flow" check). The endpoint is
`AllowAnonymous` at the routing layer only so an anonymous caller reaches the handler and gets a bare
`401` (which the Studio client reads as "no token") rather than a `302` redirect to the login page —
the handler itself refuses to issue a token to an unauthenticated principal.

The identity API routes read the same normalized principal as every other first-party route; there is no
FastEndpoints claim-type bridge.

### The scheme selector

`FoundationIdentityOpenIddict` registers a policy ("selector") scheme, `Elsa.Identity.Selector`,
that becomes the host's default authenticate/challenge scheme (unless the host chose its own). Per
request it forwards to the right concrete handler:

| Request shape | Forwards to |
|---|---|
| `Authorization: Bearer` with a **first-party** JWT (issuer matches `OpenIddictIdentityOptions.Issuer`, or unparseable) | OpenIddict validation handler |
| `Authorization: Bearer` with a **foreign** issuer | the external OIDC JwtBearer scheme (`Elsa.Identity.Oidc.Jwt`), if registered |
| No bearer, but the identity cookie is present | the cookie scheme (`Elsa.Identity.Cookie`), if registered |
| Anything else | OpenIddict validation handler (its challenge is a clean `401`) |

Forward targets from the cookie and OIDC modules are referenced **by name only** and checked against
the scheme provider before use, so the OpenIddict module composes with — but never depends on — them.

The cookie scheme answers refused callers with `401` or `403` too, so no Elsa route redirects a script to an
HTML page. Only a route that starts a sign-in redirects to the login page: `_elsa/identity/challenge/{provider}`
declares that with `AllowCookieRedirect()`. A page of your own that relies on the Elsa cookie needs the same. A
signed-in caller without permission gets `403` there too.

---

## 5. The composition matrix

Enable these feature sets per shell. All scenarios also require `FoundationIdentityAbstractions`
(pulled in automatically) and `FoundationIdentityApi`.

### (a) Self-hosted, out of the box (the default shell)

```jsonc
"FoundationIdentityAbstractions": {},
"FoundationIdentityApi": {},
"FoundationIdentityAspNetCoreIdentity": {},
"FoundationIdentityAspNetCoreIdentityEntityFrameworkCore": { "IsDevelopmentOrDemo": true },
"FoundationIdentityOpenIddict": { "IsDevelopmentOrDemo": true }
```

Local users and roles, the backend login page, a seeded dev admin (`admin` / `Password123!`, sourced from the
`SeedAdmin*` settings in `shells.json` under `IsDevelopmentOrDemo` only — no credential constants in code),
cookie sign-in, and first-party JWT issuance. This is exactly what the
checked-in `hosts/src/Elsa.Workbench.Host/shells.json` enables. **`FoundationIdentityOidc` is also enabled in
the default shell but is inert until you configure an `Authority`/`ClientId`** — with no provider
configured, its interactive OpenID Connect handler is not even registered, and bearer validation
stays the default so unauthenticated API calls return `401`.

For production, flip both `IsDevelopmentOrDemo` flags off and supply keys + a durable connection
string — see [`identity-configuration.md`](identity-configuration.md) and §7 below.

### (b) Enterprise / external IdP

Users live in the IdP (Keycloak, Entra, Auth0, …); you do not run the local user store or login
page. Enable the OIDC module and drop the ASP.NET Core Identity + OpenIddict features:

```jsonc
"FoundationIdentityAbstractions": {},
"FoundationIdentityApi": {},
"FoundationIdentityOidc": {
  "Authority": "https://idp.example.com/realms/elsa",
  "ClientId": "elsa-server",
  "ClientSecret": "…from a secret store…"
}
```

The OIDC module registers a `JwtBearer` scheme (for API bearer validation against the IdP) and — once
a `ClientId` is present — an interactive `OpenIdConnect` scheme (for the browser redirect flow).
See §8 for per-IdP recipes.

External claims still need mapping into Elsa permissions. For a fixed-host API bearer layout, opt in through `NormalizeBearerClaims`, independent `Audience`, `ProviderId` and `TenantId`. The host supplies a matching ordinary persistence scope and explicit IAM mapping backend; the adapter validates the token, filters internal claims and loads current rules before normalization. It does not provision a local user. Without opt-in, the legacy external path remains unchanged. Interactive login/provisioning still requires its own bridge. See the [owning OIDC README](../../modules/Identity/src/Oidc/README.md) and [canonical contract](oidc-bearer-normalization.md); implementation proof is tracked separately under #2308.

### (c) Custom token issuer

Keep local users (ASP.NET Core Identity) but replace the JWT issuer. `ITokenService` is the seam:
drop `FoundationIdentityOpenIddict` and register your own `ITokenService` implementation (HashiCorp
Vault, an internal STS, a different library). The `GET /_elsa/identity/token` exchange, the `refresh`
endpoint, and the whole cookie→bearer bridge keep working unchanged because they only depend on
`ITokenService`. You are responsible for registering a matching bearer *validation* scheme (and, if
you want the selector's per-request routing, a compatible selector scheme).

### (d) Mixed: external IdP for humans + first-party tokens

Enable **both** `FoundationIdentityOidc` (humans redirect to the enterprise IdP) and
`FoundationIdentityOpenIddict` (first-party tokens for service-to-service or Studio). The scheme
selector already routes bearer tokens by issuer: first-party JWTs go to the OpenIddict validator,
foreign-issuer JWTs to the OIDC `JwtBearer` scheme (`OpenIddictIdentityOptions.ExternalBearerScheme`,
default `Elsa.Identity.Oidc.Jwt`). This is a natural composition, not a special mode.

---

## 6. How Studio consumes it (end to end)

Studio **never renders login UI** — that is a locked product decision. It drives the backend surface
and the backend owns every login screen. The full flow:

```mermaid
sequenceDiagram
    participant SPA as Studio SPA
    participant API as /_elsa/identity/*
    participant Login as Backend login page / IdP
    SPA->>API: GET /_elsa/identity/bootstrap
    API-->>SPA: ownership mode + provider list (with challenge metadata)
    SPA->>API: GET /_elsa/identity/challenge/{provider}
    API-->>Login: 302 → backend login page (local) OR external IdP redirect
    Login-->>SPA: sign-in → session cookie established
    SPA->>API: GET /_elsa/identity/session
    API-->>SPA: authenticated session
    SPA->>API: GET /_elsa/identity/token (credentials: include)
    API-->>SPA: 200 { accessToken, expiresAt }
    SPA->>SPA: attach Authorization: Bearer <token> on HTTP + SignalR, until a minute before it expires
    Note over SPA,API: on 401 → re-probe session → re-fetch token → retry a read once (a write is not sent again)
```

The `/_elsa/identity/*` surface (`FoundationIdentityApi`):

| Route | Method | Purpose | Auth |
|---|---|---|---|
| `_elsa/identity/bootstrap` | GET | Ownership mode + enumerated providers (id, kind, display name, challenge metadata). | anonymous |
| `_elsa/identity/capabilities` | GET | Provider/capability discovery. | requires `identity/providers:read` |
| `_elsa/identity/challenge/{provider}` | GET | Redirect into the provider's challenge (backend login page for local; IdP redirect for OIDC). | anonymous |
| `_elsa/identity/session` | GET | The current `AuthSession` (status/subject/roles/permissions/freshness) for the caller. | anonymous (reports "anonymous" when no session) |
| `_elsa/identity/token` | GET | **Cookie→bearer exchange.** Mints a JWT for the cookie principal; bare `401` when anonymous. | interactive schemes only |
| `_elsa/identity/refresh` | POST | Token-based refresh (`ITokenService.RefreshAsync`) for first-party/API clients. | anonymous (validates the refresh token) |
| `_elsa/identity/logout/{provider}` | POST | Ends the provider's own session, authenticated under the provider's scheme (for the first-party provider, the identity cookie): revokes every live token issued to that session's normalized subject (all of them, not only those from the cookie exchange), so an old refresh token gets `401`, then invalidates and signs out that session. A bearer beside that session is ignored, so it never decides whose tokens are revoked. With no provider session (bearer-only), logout signs out the bearer's own subject: it revokes that subject's live tokens and rotates its security stamp when the subject resolves to a tenant-bound Identity user; a subject that is no Identity user is only revoked, and the answer is still `204`. If revocation fails, including a store that declines one entry, it answers `503` and leaves the session intact, so the sign-out can be retried. | anonymous |
| `_elsa/identity/login` | GET / POST | The backend-served login page (GET) and credential post (POST) — from the ASP.NET Core Identity EF Core feature. | anonymous |

The Studio cookie-refresh loop **re-probes `GET /_elsa/identity/session`** and, on a live cookie,
re-fetches `GET /_elsa/identity/token`; it does not use the token-based `POST /refresh` (that endpoint
serves API/first-party token clients). The same bearer is attached to both HTTP requests and the
ConsoleStream SignalR hub via an access-token factory, which refreshes first because a hub connection can't report a refused token. A browser can't set headers on a WebSocket, so
the hub's connection has the token in the `access_token` query parameter, and the selector scheme prefers a
first-party token there to the cookie, as it does for the header.

---

## 7. Security posture

**API routes are secured per route.** No fallback authorization policy is registered, so a route is protected
only by the security it declares. Each first-party route declares a security disposition as endpoint metadata
(`ElsaEndpointConventions`, plus Foundation Identity's `RequirePermission(...)`): a public route opts out
individually with `AllowPublic(category, reason)`, and every other route requires a permission, a named policy, or a
host credential. In the hosts and API slices they capture, the endpoint-manifest checks in the test suite reject a
route with no disposition or more than one. When `FoundationIdentityOpenIddict`, or `FoundationIdentityOidc` with
`IsDefault`, is composed, the selector or OIDC JwtBearer scheme becomes the default challenge scheme, so an
unauthenticated call to a permission- or policy-protected route gets `401`. A host-chosen `DefaultScheme` always
wins if you want to override. Host-credential routes, such as the management API and the OTLP receiver, answer
from their own credential check (an endpoint filter or the handler) instead.

**There is no auth off-switch for API routes.** The `ApiSecurity.AllowAnonymous` kill-switch was removed with the
FastEndpoints surface ([#1405](https://github.com/elsa-workflows/elsa-foundation/pull/1405)), and no setting
replaces it. An `ApiSecurity` entry left in a shell's feature list names a feature that no longer exists; CShells
logs a warning and activates the shell without it.
**Workflow HTTP routes.** The route that serves HTTP Endpoints is public, because each endpoint decides who may call it.
An endpoint with `Authorize` or a `Policy` uses the shell's default scheme and policies, as `RequireAuthorization` does.
See [protect HTTP endpoints](../../website/docs/essentials/protect-http-endpoints.md). Standalone HTTP resources have their own
`sourceAccess` setting and require a saved invocation grant. See
[standalone HTTP management and authorization](../standalone-triggers.md).

**Antiforgery on the login form.** The backend login page embeds an antiforgery token (form field
`__csrf`) and the paired cookie; the `POST /_elsa/identity/login` HTML-form flow validates it before
checking credentials. JSON API callers never carry the field/cookie and are unaffected.

**Cookie policy.** The sign-in cookie is `HttpOnly`, `SameSite=Lax`, sliding-expiration, and — outside
`IsDevelopmentOrDemo` — `SecurePolicy=Always` (HTTPS-only). Serve over HTTPS in production or the
browser drops the cookie. Host the Studio SPA **same-origin** so the cookie flows with
`credentials: include`; cross-origin needs CORS + `SameSite=None; Secure`.

**Production key requirements.** Outside `IsDevelopmentOrDemo`, a missing, malformed, or short OpenIddict
signing key fails startup, which for a shell host means shell activation (see
[`FoundationIdentityOpenIddict`](identity-configuration.md#foundationidentityopeniddict)). A missing key never
silently degrades to an insecure default.
The `SigningKey` must be a base64-encoded PKCS#8 RSA private key (RS256) of at least 2048 bits. Placeholder
values such as `changeme` or `secret` fail because they do not decode to an RSA key, and a well-formed key
under 2048 bits is refused by size. Generate one with the
[command in the configuration guide](identity-configuration.md#foundationidentityopeniddict).
Non-HTTPS provider metadata is refused by ASP.NET Core's own OpenID Connect and JWT bearer handlers while
`OidcAuthenticationOptions.RequireHttpsMetadata` is `true` (the default). That check runs when a handler's options
are first built, not at shell activation: `/health/ready` stays green, and requests that authenticate through the
OIDC handlers fail with an `InvalidOperationException` saying the metadata address must use HTTPS. When the OIDC
scheme is the shell's default, or its interactive handler is registered, that is every request.
**Recommendation: set a distinct
`EncryptionKey` from `SigningKey` in production** — the encryption key otherwise defaults to a value
domain-separated from the signing key, and separating them is stronger.

For the exact settings, generation command, and the full **go-live checklist**, see
[`identity-configuration.md`](identity-configuration.md).

---

## 8. Per-IdP recipes for the Oidc module

The `FoundationIdentityOidc` feature applies its shell settings to `OidcAuthenticationOptions`. The
module configures the standard ASP.NET Core `OpenIdConnect` handler (`ResponseType = "code"`,
`SaveTokens`) and a `JwtBearer` handler for API validation. The options, and which of them are
`shells.json` settings:

| Option | Shell setting | Meaning | Default |
|---|---|---|---|
| `Authority` | yes | The IdP's issuer / discovery authority (`.well-known/openid-configuration` base). | — (required) |
| `ClientId` | yes | The interactive OAuth client id; supplies the legacy bearer audience only when Audience is absent. | — (required to enable the interactive handler) |
| `Audience` | yes | Independent API bearer audience; absent uses ClientId, explicit blank refuses normalization. | absent |
| `NormalizeBearerClaims` | yes | Enable the guarded fixed-host bearer mapping bridge. | `false` |
| `ClientSecret` | yes (secret) | Client secret for the confidential code flow. | — |
| `RequireHttpsMetadata` | yes | Require HTTPS for IdP metadata. Keep `true` in production. | `true` |
| `IsDefault` | yes | Default-scheme election and the default provider in `bootstrap`. | `true` |
| `AuthenticationScheme` | no | The interactive OpenIdConnect scheme name. | `Elsa.Identity.Oidc` |
| `JwtBearerScheme` | no | The API bearer-validation scheme name. | `Elsa.Identity.Oidc.Jwt` |
| `ProviderId` | yes | Static provider namespace for mapping and provider metadata. | `oidc` |
| `DisplayName` | no | Provider display name. | `External OIDC` |
| `ChallengePath` | no | The challenge redirect path. | `/_elsa/identity/challenge/oidc` |
| `TenantId` | yes | Static mapping tenant; opt-in requires a matching host persistence scope. | `null` |
| `Enabled` | no | Provider enablement. | `true` |

A key under `FoundationIdentityOidc` that is not a shell setting is silently ignored, not rejected.
Code-only options are set through `AddFoundationIdentityOidc(configure)` when a host composes the
module in code instead of through the feature. Only that delegate is read at registration time, so
`ClientId` and the two scheme names must come from it (or from the feature's settings): a `ClientId`
supplied through `services.Configure<OidcAuthenticationOptions>` alone does not register the
interactive handler.

### Keycloak

```jsonc
"FoundationIdentityOidc": {
  "Authority": "https://keycloak.example.com/realms/elsa",
  "ClientId": "elsa-server",
  "ClientSecret": "…from a secret store…",
  "RequireHttpsMetadata": true
}
```

The realm URL is the authority; discovery resolves at `{Authority}/.well-known/openid-configuration`.
Keycloak does not put the client id in an access token's `aud` by default, so add an audience mapper
for `elsa-server` or bearer validation refuses the token. For a local Keycloak served over plain
HTTP, set `RequireHttpsMetadata` to `false`. Map Keycloak realm/client roles to Elsa permissions via
the claim-mapping seam (see the gap below).

### Microsoft Entra ID

```jsonc
"FoundationIdentityOidc": {
  "Authority": "https://login.microsoftonline.com/<tenant-guid>/v2.0",
  "ClientId": "<application-client-id>",
  "ClientSecret": "…from a secret store…",
  "RequireHttpsMetadata": true
}
```

Use the v2.0 authority so the discovery document and issuer line up with the validated `aud`
(`ClientId`). App roles or group claims from Entra become Elsa permissions via claim mapping.

### Auth0

```jsonc
"FoundationIdentityOidc": {
  "Authority": "https://<your-tenant>.auth0.com/",
  "ClientId": "<auth0-client-id>",
  "ClientSecret": "…from a secret store…",
  "RequireHttpsMetadata": true
}
```

The trailing slash on the Auth0 authority matters (it must match the token `iss`). For API bearer
validation you will typically also configure an Auth0 API audience — see the gap below.

### Honest gaps in the Oidc recipes

The Oidc module is intentionally thin, and two things a full IdP integration usually wants are **not
yet options on the module** — do not expect them to work from configuration alone:

1. **No `Scopes` option.** The module does not surface a scopes setting; the OpenIdConnect handler
   uses ASP.NET Core's defaults (`openid`, `profile`). If your IdP requires additional scopes (e.g.
   an Auth0/Entra API audience/scope, or `email`/`groups`), there is currently no config key for it —
   you would configure the handler yourself via `AddFoundationIdentityOidc(configure)` or a
   `PostConfigure<OpenIdConnectOptions>`/`PostConfigure<JwtBearerOptions>`. Use the separate `Audience` setting for an API audience.

2. **Interactive admission is separate.** The opt-in bearer bridge uses current owned mappings without a local account. It does not normalize interactive OIDC login or call `IPrincipalFactory`; an interactive integration supplies that bridge or explicitly composes the optional managed modules below. Default-false bearer behavior stays compatible. Dynamic tenancy, multiple normalized external schemes and deployed IdP interoperability remain separate proof boundaries.

---

## Related docs

- [`identity-configuration.md`](identity-configuration.md) — operator settings, keys, cookie/CSRF hardening, dev defaults, and the production go-live checklist.
- [`../plans/studio-bearer-token-issuance.md`](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/plans/studio-bearer-token-issuance.md) — the design rationale for the bearer-issuance stack (now implemented).
- [`../glossary/elsa.md`](../glossary/elsa.md) — canonical short definitions.

## Optional managed external admission

Elsa users, role definitions and permissions remain in Elsa's IAM authority. Providers supply validated
identity evidence. Links identify tenant, logical connection, exact issuer and opaque subject; legacy
issuer-less links never provide a fallback into that qualified namespace.

Unknown identities are rejected by default. Named integrator implementations of `IExternalProvisioningPolicy`
can provision users with existing saved Elsa roles or match eligible users under explicit evidence and
delegation rules. Preview assesses policy without admitting a user or issuing a normal session. Returning
linked users retain saved manual assignments. External group mappings and session role grants are excluded.
`PrincipalFactoryContext` accepts `(TenantId, UserId, Provider?)` after admission; the factory checks current
user/membership eligibility and projects saved authority. The earlier automatic-provisioning factory shape
is retired as a pre-GA source change. Direct bearer normalization retains its separate opt-in bridge.

Token subject isolation preserves current-main canonical-user key bytes and persisted token/subject proof.
Canonical users use tenant/user scope; non-user subjects additionally require validated provider and issuer.
The runtime checks current user and selected-session eligibility before refresh redemption. Protected durable
sessions bind the exact admitted link revision; historical content lacking that authority fails closed.
These are prepared source behaviors, not current-source execution results.

The [managed runtime](../../modules/Identity/src/ExternalAuthentication/Elsa.Foundation.Identity.ExternalAuthentication/README.md)
and [HTTP API](../../modules/Identity/src/ExternalAuthentication/Api/README.md) own composition,
full deployment overrides, callbacks, preview and guarded link/session administration. The optional API connects
admission to the canonical cookie/token pipeline; upstream role names grant no Elsa permissions automatically.
The [owned qualification sources](../../tools/identity/ExternalAuthentication.Probe/README.md) cover controlled
providers, Keycloak, composed studio/Workbench and separate-process stores. Their new split remains unrun.
[Historical evidence](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/1212-external-authentication/evidence.md) is attributed to its original source;
it does not establish acceptance of these candidates or universal cross-site/deployment compatibility.
