# Reference Docs

Reference docs preserve worked examples, historical case studies, and explanatory walkthroughs that support the constitutions without being the enforceable gate surface.

Use the constitution files in `.specify/memory/` for gates, allowed exceptions, draft/provisional state, ratification metadata, and governance. Review-only gates are listed in [docs/contributing/review-checklist.md](../contributing/review-checklist.md). Use these reference docs when a gate points to an example or when a future session needs the longer reasoning trail.

## Contents

- [Workflow definition values](workflow-definition-values.md) - requiredness, TYPE nullability and portable engineer null policies.

- [Elsa worked examples](elsa-worked-examples.md) - Elsa-specific examples, the elsa-core case study, and the long form of Elsa §E2.2-§E2.9 and §E5 moved out of `constitution.md` by #2578.
- [Framework examples](framework-examples.md) - synthetic and application-instance examples formerly embedded in `constitution-framework.md`.
- [Architecture rationale](architecture-rationale.md) - explanatory context, rejected alternatives, and decision rationale moved out of the constitutions.
- [Refactoring methodology](refactoring-methodology.md) - the three-step method behind framework §2.18.
- [Elsa domain tree](elsa-domain-tree.md) - the purpose of each root-level Elsa domain pinned in Elsa §E2.1.
- [Elsa type naming](elsa-naming.md) - examples and terminology for the [Elsa §E6 naming rules](../../.specify/memory/constitution.md#e6-type-naming-rules).
- [Package and identifier renames](package-renames.md) - the old-to-new map of every pre-GA clean break that renamed packages or persisted identifiers, starting on 9 November 2026.
- [Agent preferences](agent-preferences.md) - committed catalog of local agent preference file rules and templates; personal selections belong in `.agent-prefs/`.
- [Git operating models](git-operating-models.md) - maintainer organization-branch and contributor fork workflows; no publication-time model selection is required.
- [Spec lifecycle](spec-lifecycle.md) - how specs under `specs/` are numbered, the closed status vocabulary, when a spec reaches a terminal status, and why specs are never moved or deleted.
- [First-user prompt options](first-user-prompts.md) - simple prompts for new architects and engineers entering the workspace.
- [Developer solution filters](developer-solution-filters.md) - the generated Core and Workbench `.slnf` views, plus the on-demand integration filter, for faster inner-loop work without weakening the full solution gate.
- [NuGet lock files](nuget-lock-files.md) - the committed `packages.lock.json` files, locked restores in CI, and how to update the lock files on a package bump.
- [Identity generators](identity-generators.md) - swappable `IIdentityGenerator` strategies (UUIDv7, short 64-bit, Snowflake, GUID) for short/sortable entity ids.
- [Activity Definition authoring composition](activity-definition-authoring-composition.md) - host opt-in/opt-out guidance for provider-neutral authoring, Activity Graph design, and Activity Graph runtime features.
- [Authentication architecture](authentication-architecture.md) - integrator guide to the auth stack: the two-plane (IAM vs protocol) architecture, the module taxonomy, OpenIddict-as-IdP vs Oidc-as-relying-party, cookies vs JWTs, the composition matrix per deployment scenario, how Studio consumes it, security posture, and per-IdP recipes.
- [Identity configuration](identity-configuration.md) - operator-facing configuration for the first-party auth stack (features, keys, cookie/CSRF hardening, dev seeding) with a production go-live checklist.
- [Audit events](audit-events.md) - the log entries for sign-ins and access to workflow values: how to export them, their attributes, and roles for people who look into runs.
- [Complete activity](complete-activity.md) - what emitters write to end a graph activity with a named outcome.
- [DMN profile](decisions-dmn-profile.md) - the DMN 1.3 subset that business decisions accept.
- [Expression and import contract](expression-and-import-contract.md) - input-binding expressions and how Elsa 3 memory references convert.
- [Activity input authoring](activity-input-authoring.md) - the attributes that give an activity input its editor and options.
- [OIDC bearer normalization](oidc-bearer-normalization.md) - the opt-in claim normalization for bearer tokens.
- [Standalone trigger transports](standalone-trigger-transports.md) - what the HTTP, Event and schedule trigger sources must do.
- [Value adapters](value-adapters.md) - the written contracts of the JavaScript, activity input and output, and Liquid value adapters: what each accepts and produces, what is lossless, lossy or refused, and the codes (spec 1228).
- [Writes to one variable whose order is not defined](variable-write-order.md) - the unordered-write warning, last-commit-wins semantics and the limits of the analysis (spec 266).
- [HTTP workflow authoring](http-workflow-authoring.md) - create, publish, and send a real request to an HTTP workflow in Studio; explains Sync and Async responses and legacy metadata behavior.
- [Elsa 3 migration readiness: reusable workflows](elsa3-migration-readiness.md) - what to check and change in Elsa 3 reusable workflows and their callers before the collection import, each check with the diagnostic code it prevents, and how to read the apply result (spec 246).
- [Elsa 3.9 to Elsa 4 permission mapping](elsa3-permission-mapping.md) - the `{resource}:{verb}` permission shape and matching rules, the Elsa 4 permission vocabulary, and the mapping from every built-in Elsa 3.9 permission (ADR 0085 D2, D8).
- [Generic OAuth2 connector](elsa-integrations-oauth2.md) - Elsa Integrations `#2727` scheme (`oauth2`) for the foundation `http` connection: callback path, CAS refresh, secret masking, and `Elsa.Integrations.Sdk` v1.
- [Integrations SDK testing](../../modules/Integrations/src/Sdk/Elsa.Integrations.Sdk.Testing/README.md) - `Elsa.Integrations.Sdk.Testing` test fakes (`ConnectorHarness`, in-memory secrets and HTTP) for connector tests; production connectors do not reference it.
- [Slack connector](elsa-integrations-slack.md) - Elsa Integrations `#3322` Slack Web API activities on the foundation `http` connection: BYO Slack app, scopes, and `{PublicBaseUrl}/_elsa/connections/oauth/callback`.
- [Microsoft 365 connector](elsa-integrations-microsoft365.md) - Elsa Integrations `#3330` Microsoft Graph v1.0 activities on the foundation `http` connection: BYO Entra app, delegated scopes, and `{PublicBaseUrl}/_elsa/connections/oauth/callback`.

## Proposed designs

These pages describe designs that are under review. They are not the current architecture and are not approved.

- [Engine walkthrough](https://vowful-mustard-pd8t.here.now/) - an interactive, illustrated walk through the proposed clean-slate execution engine: the three layers (actor runtime, durable actors, actor types such as a workflow instance), the storage contract, the fenced commit, messages and the inbox, persistence modes, synchronous HTTP, the projector and the viewer's read path, the cost model, and the decisions of 12 November 2026. Design draft 5; not yet approved. The written design is the [design record](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/README.md).
