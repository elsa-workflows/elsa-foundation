# Elsa 3.8/3.9 parity: identity administration and scope

Status: accepted (owner decisions 2026-10-15; external-authentication amendments 2026-11-04). Sipke Schoorstra approved D1–D11 below exactly as recommended:
[owner decision on valence-works/strategy#8](https://github.com/valence-works/strategy/issues/8#issuecomment-6183509892)
(maintainers only). Some details in D2, D8 and D9 come from rows 1.8, 3.3 and 1.4 of the same approved plan.

Program: Elsa 3.8/3.9 parity #2771, goal bucket [`elsa3-parity`](../program-goals/elsa3-parity.md). Planning record
and full assessment:
[valence-works/strategy#8](https://github.com/valence-works/strategy/issues/8) (maintainers only). Constrained by
[ADR 0080](0080-elsa-4-simplification-decisions.md) (simplification decisions). In this ADR, D1–D11 are this ADR's
decisions; cite them as "ADR 0085 D7" to keep them apart from ADR 0080's numbering.

## Context

Elsa 4 is an unreleased preview. Sipke wants it to do what Elsa 3.8 and 3.9 do. Every change in the eight
elsa-core 3.8.x and 3.9.x releases was checked against Elsa 4 (main at `d2acadc`): of 99 changes, 33 are already
covered, 22 carry over as they are, 23 need adapting to Elsa 4's model and 21 can be dropped.

Elsa 4 is already level on diagnostics, the dashboard API, secrets, the outbox and commit atomicity, OpenTelemetry,
Weaver, BPMN, output conversion and most of the security hardening. The big gap is identity administration.
Elsa 4 has a sound identity design ([authentication architecture](../reference/authentication-architecture.md),
[identity configuration](../reference/identity-configuration.md)): an IAM plane apart from a protocol plane,
FoundationOwned / ExternalOwned / Hybrid ownership modes, one permission evaluator, OpenIddict-issued tokens, and
store contracts for users, roles, applications, credentials, external identity links, claim mapping and provider
configuration. What it lacks is everything on top: no API or Studio screen to manage users, roles, API keys or
SSO providers; interactive OIDC sign-in neither links nor creates an Elsa user; only one OIDC provider, from shell
settings; no request-level tenant resolution; and no way to bring Elsa 3 identities across.

Elsa 3 users will also arrive with 3.9 roles written in 3.9's `resource:verb` permission names, and with
integrations that authenticate by API key.

## Decisions

### D1: Built-in user store and external IdPs, both

Elsa 4 supports both, chosen per deployment through the existing ownership modes. The built-in store stays on by
default, for self-hosting and Elsa 3 parity; external OIDC is an option. Studio's admin screens follow the active
provider's capabilities and are hidden when users live in the IdP.

*Why:* the ownership modes already model this, and dropping either side breaks a large group of Elsa 3 users.

### D2: Elsa 3.9's permission vocabulary on Elsa 4's evaluator

Permissions are renamed to 3.9's `resource:verb` shape with trailing-`*` matching of child resources; `*` stays
superuser. This ADR does not fix the character that separates a parent resource from a child resource; #2773 picks
that one rule, and the API, the mapping table and Studio (#2781, #2782) all use it. The `identity/*` and `resource/*`
forms in those issues are illustrative, not the decision. Elsa 4 keeps its single evaluator. The implication catalog
shrinks to one rule: `manage` implies `read`. Unknown grants log a startup warning. A 3.9 → 4 mapping table is published.

*Why:* renames are cheap before GA and expensive after; 3.9 roles then migrate almost one to one, and the docs read
the same in both products. Porting 3.9's evaluator would add a second authority for no gain.

### D3: OIDC providers from settings, with optional explicit database overrides

Shell settings stay the deployment baseline and are read-only in Studio. Database-backed providers are opt-in. A
same-key database record does not automatically replace a deployment-defined provider. Where deployment policy permits
it, an authorized administrator deliberately creates or promotes a complete Studio override. That full document
shadows the baseline without field merging. A disabled effective override continues to shadow; archiving or removing
it reveals the baseline, and restoring it reinstates the override. Studio explains the resulting effective state
before applying the change. Logical provider keys and existing identity links survive source transitions; record IDs
are separate. Client secrets are always Elsa Secrets references, never inline values.

**Owner amendment:** Sipke selected explicit Studio overrides on 31 October 2026, recorded in
[#3579](https://github.com/elsa-workflows/elsa-foundation/issues/3579), and authorized end-to-end delivery on
4 November in the [delivery record](https://github.com/elsa-workflows/elsa-foundation/issues/3579#issuecomment-6627537005).
This supersedes D3's original automatic same-key shadowing rule. The other accepted decisions remain in force.

*Why:* this is Elsa 3.8's model, which operators already understand, and it keeps configuration-as-code deployments
deterministic.

### D4: Provisioning policies assign existing Elsa roles

Owner amendment, 4 November 2026 ([recorded owner choice](https://github.com/elsa-workflows/elsa-foundation/issues/3579#issuecomment-6883622002)):
an integrator's provisioning policy can assign saved existing Elsa roles
when creating an external user. Later managed sign-ins use saved Elsa memberships and preserve manual assignments.
Omit external group-to-role mappings for now, including session-only grants and recurring provider-managed saved
memberships. Provider role/group names confer no automatic authority and never define Elsa permissions.

This supersedes D4's planned recurring mapping for managed external connections. The existing explicitly configured
direct-bearer normalization bridge is separate. Deployment role boundaries and the administrator's delegation
permissions constrain provisioning choices.

**Owner amendment, 30 December 2026:** session-only mapping is in. The settings of a host can map a claim value of a
managed connection to an existing Elsa role. The role holds for that session, which then lasts 30 minutes by default,
and is never saved on the user. It is off unless configured, and it only counts for connections from the settings of the
host, because someone who manages connections in Studio could otherwise appoint their own role provider. Recurring
provider-managed saved memberships stay out.

*Why:* Elsa owns users, role definitions and permissions; integrators can decide initial membership through the
programmable policy without introducing a second source of ongoing membership authority.

### D5: Unknown external users are rejected by default

By default, an external identity with no link is refused. Per provider, an admin can opt in to creating the user on
first sign-in (JIT) with static default roles. Elsa never links by email unless a verified-email matcher is enabled
explicitly. Links are keyed by (tenant, provider, issuer, subject).

*Why:* safe by default; email is not a stable or trustworthy key across IdPs.

### D6: Host-wide identity for v1, designed for per-tenant later

Providers and users are host-wide in v1; every record carries its tenant id, as today. The design must let
per-tenant providers and users follow. Tenant resolution is decided separately, token claim first, then host or
header.

*Why:* it matches Elsa 3.8 and the records already carry tenant ids, so per-tenant identity can follow without a
data migration.

**Owner amendment, 4 December 2026 (recorded with [ADR 0097](0097-elsa-4-multi-tenancy-contract-level-scope.md)):**
GA retains host-wide identity providers and user accounts, with users belonging to one or more tenants through
memberships and tenant-scoped grants. Switching a tenant preserves sign-in and creates a fresh authorized
tenant session and persistence scope. This clarifies the difference between a host-wide account and
tenant-owned membership and permission records; the identity program's #4145 owns the actual representation.
Tenant resolution follows the configured hostname, path-prefix, authenticated-claim or fixed-tenant strategy
in ADR 0097 (c), with consistent indications and authorization. Per-tenant identity providers remain deferred.
This supersedes D6's earlier assumption that every identity record carries a tenant id and its token-first,
host-or-header resolver order. The host-wide identity direction remains.

### D7: The backend keeps owning the login page

Studio still never renders login. Elsa 3.8's login-method chooser and the Classic theme come to the backend login
page. Studio gets a sign-out button in its app bar.

*Why:* keeping credentials out of the Studio bundle is an existing locked decision, and nothing in Elsa 3's UI needs
Studio-rendered login.

### D8: Elsa 3 identities come across through a one-shot import

A one-shot import (CLI or admin endpoint, dry-run report first) brings users, roles, applications and OIDC
connections across. Elsa 3 password and API-key hashes are kept behind a legacy verifier that rehashes on the first
successful sign-in, so nobody has to reset. Roles are rewritten through the D2 mapping table.

*Why:* no forced resets and no lasting compatibility layer to maintain.

### D9: API keys carry over

API keys are built on Elsa 4's application and credential records: hashed at rest, shown once, rotatable and
revocable, authenticated into the normal principal pipeline. OAuth client credentials can follow later.

*Why:* many Elsa 3 integrations depend on API keys.

### D10: Non-identity scope

- **Webhooks and User Tasks: yes**, after identity; User Tasks needs participants.
- **StateMachine: scoped owner-requested revisit, 4 November 2026**; the separate
  [StateMachine program #3815](../program-goals/state-machine.md) owns design and delivery of hierarchical
  and parallel state machines. [ADR 0080 D0](0080-elsa-4-simplification-decisions.md#d0--focus) records the
  authorization and sequencing. This supersedes the earlier deferral for StateMachine only, without
  activating other parity phases or approving its still-open detailed design.
- **MQTT:** belongs to Elsa Integrations, not this program.
- **LDAP: no.** Use an external IdP.

*Why:* identity comes first because the other modules depend on it: User Tasks assigns work to participants, which
needs users and roles, and Webhooks needs API keys and permissions to secure its endpoints. StateMachine was initially
deferred because BPMN already models most state-driven flows; the owner's 4 November demand revisits that choice
through its own named program. MQTT is a transport integration, which Elsa Integrations owns.
LDAP is dropped because an external IdP (for example Active Directory through OIDC) covers it without Elsa owning a
directory protocol.

### D11: Tracked as the `elsa3-parity` program goal

Parity work is tracked as a new `elsa3-parity` program goal in this repository
([goal bucket](../program-goals/elsa3-parity.md), program issue #2771, label `elsa3-parity`). #1152 stays the record
of activity-surface gaps. This is a named owner exception to [ADR 0080 D0](0080-elsa-4-simplification-decisions.md#d0--focus)'s
parking and two-program cap, recorded there as the 15 October amendment.

*Why:* #1152 has no program bucket and records activity-surface gaps only, while parity spans identity, tenancy,
import and modules and needs its own queue, label and owner to be planned and capped like any other program.

## Consequences

- Work proceeds in phases. Phase 1, users and roles, is filed now: the permission vocabulary (#2773), user store
  queries (#2774), API keys (#2775), Studio sign-out (#2776), the users API (#2777), the roles and permissions API
  (#2778), escalation and last-admin guards (#2779), Studio Users (#2780) and Roles (#2781) pages, and Studio
  permission gating (#2782).
- Phase 2 (external OIDC: provisioning on sign-in, provider registry, provisioning-policy roles, Studio SSO pages) is
  filed once Phase 1 is under way. Phases 3 (tenancy, Elsa 3 import), 4 (runtime operations) and 5 (Webhooks, User
  Tasks, secrets in expressions) follow.
- The D2 rename touches every permission check and seeded role. It lands first in Phase 1 so later issues use the new
  names.
- The rest of ADR 0080 applies to this program as to any other work.

## Considered options

The planning record lists the options per decision. The main ones not taken: external-IdP-only identity (D1),
keeping Elsa 4's dotted permission keys (D2), database-only provider storage (D3), claim → permission pass-through
(D4), auto-linking by email (D5), per-tenant identity in v1 (D6), Studio-rendered login (D7), docs-only migration or a
live compatibility layer (D8) and dropping API keys in favour of client credentials (D9).
