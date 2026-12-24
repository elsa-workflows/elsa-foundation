![Elsa 4, a modern .NET workflow engine, illustrated with branching activity paths, a modular runtime and layered checkpoints](docs/assets/elsa-foundation-header.png)

# Elsa Foundation

`elsa-foundation` is the transitional Elsa 4 foundation workspace.

The repository contains the Elsa backend, Studio and extensions:

- `essentials/`: built-in backend libraries, tests and build analyzers.
- `server/apps/`: deployable backend hosts.
- `studio/`: the Studio shell, shared UI, tests and frontend tooling.
- `extensions/<capability>/`: optional backend implementations, tests and Studio components where present.

Open `Elsa.Server.slnx` for the Server and backend extensions, or `studio/Elsa.Studio.slnx` for Studio.

Shared engineering documentation, tools and workflows remain at the root. Public Elsa 4 documentation source lives in `website/docs/` and syncs to GitBook. Server and Studio retain independent builds and package identities.

These repositories develop the Elsa 4 preview. Elsa 3 uses the separate [elsa-core](https://github.com/elsa-workflows/elsa-core) and [elsa-studio](https://github.com/elsa-workflows/elsa-studio) repositories.

- **Try Elsa 4:** [run Workbench and Studio from published Docker images](docker/compose/README.md#quick-start--published-images-no-clone-or-build).
- **Contribute to the server:** follow the [Elsa Foundation contribution guide](CONTRIBUTING.md).
- **Contribute to Studio:** follow the [Elsa Foundation Studio contribution guide](studio/CONTRIBUTING.md).

## Screenshots

Elsa Studio running against Workbench from the [published Docker images](docker/compose/README.md#quick-start--published-images-no-clone-or-build). Captured with Studio rev `7cb2f2c2`; Write Line `4.0.5-preview`, Flowchart `4.0.3-preview`; the preview UI may change.

| Designer | Completed run |
| --- | --- |
| <img src="website/docs/assets/elsa4/elsa4-04-designer_studio-7cb2f2c2_act-4.0.5-preview.png" alt="Studio designer with one Write Line activity" width="420"> | <img src="website/docs/assets/elsa4/elsa4-07-run-timeline_studio-7cb2f2c2_act-4.0.5-preview.png" alt="Completed run 14J7GJS3fOg with execution timeline" width="420"> |

See [Your first workflow](website/docs/essentials/first-workflow.md) for the full walkthrough.

## Philosophy

Elsa Foundation should be a thin protocol, not a fat one.

Its job is to define the narrow shared surface that lets modules cooperate: domain language, core contracts, extension points, invariants, and the quality gates needed to keep the system understandable. It should not become a platform-shaped dependency that every feature inherits by default.

Modules should stay opt-in. A shell composes only the capabilities it needs, and features such as persistence, HTTP, JavaScript, scheduling, and host-specific integrations should enter through explicit dependencies and composition. Keeping the foundation thin makes coupling visible, protects extension authors from choices they did not select, and keeps feature-workspace assets movable as Elsa continues the modular refactor.

## Start here

- [Embed Elsa in a .NET app](extensions/Hosting/src/Elsa.Hosting/README.md), with the [HelloElsa sample](samples/HelloElsa)
- The process entry point is [`server/apps/Elsa.Workbench.Host/Program.cs`](server/apps/Elsa.Workbench.Host/Program.cs); which features it composes is decided by [`server/apps/Elsa.Workbench.Host/shells.json`](server/apps/Elsa.Workbench.Host/shells.json).
- Use `Elsa.Workbench.Host` for local development. Deployment [Docker profiles](docker/profiles/README.md) derive from `Elsa.Foundation.Host`.
- Follow [a workflow from API request to commit](docs/how-a-workflow-executes.md). If a run seems stuck, [compare the tests for activity waits, workflow suspension, and faults](docs/contributing/validation-matrix.md#where-can-i-find-a-focused-test).
- [AGENTS.md](AGENTS.md) is the provider-neutral entrypoint for AI agents and engineers.
- [docs/README.md](docs/README.md) routes to glossary, skills, maps, reports, and architecture orientation.
- `.specify/memory/constitution-framework.md` and `.specify/memory/constitution.md` are the two-layer constitution and should be treated as quality gates, not as the primary learning path.

## Repository role

This repo currently supports two roles:

- **Feature development:** shipping and testing Elsa foundation features through Speckit specs under `specs/`.
- **Architecture development:** reviewing, revising, and verifying the modular framework constitution and Elsa-specific architecture.

Feature-development workflows remain here for now, but the documentation and operating model are shaped so they can move to a future `elsa-workspace` repository with minimal churn.

## Build

```powershell
dotnet build Elsa.Server.slnx
```

For faster inner-loop work, open or build one of the committed
[developer solution filters](docs/reference/developer-solution-filters.md). The full solution remains
the completion gate.

To build and run the backend from source, check readiness, and execute a sample workflow, follow the
[backend source quickstart](docs/contributing/backend-source-quickstart.md). To pair that Workbench with
Studio from `studio/` in this repository, follow the
[Studio source quickstart](studio/docs/contributing/studio-source-quickstart.md).

## Supported management APIs

Management-client APIs are owned by their Elsa domains and can be composed directly by custom applications.
`Elsa.Workbench` is a reference composition, not the implementation home of a server-wide management facade.

The canonical areas are Workflow Design, Activity Design, Expressions, Publishing, Runtime, and
[API Capabilities](essentials/src/Api/Capabilities/Elsa.Api.Capabilities/README.md). An authenticated client loads one shell-relative
`GET /capabilities` document, then follows the advertised domain links. Omitted domain features advertise no
capability and expose no routes; endpoint-level action permissions remain authoritative.

See the [domain-owned API specification](specs/220-domain-owned-apis/spec.md),
[OpenAPI contract](essentials/tests/Architecture/Tests/Baselines/management-api.openapi.yaml), and
[validation quickstart](specs/220-domain-owned-apis/quickstart.md) for composition and compatibility details.

Workbench supports BPMN authoring and XML interchange. The [BPMN composite](extensions/Bpmn/src/Composite/README.md)
registers providers for start triggers and recurring schedules. The current workflow kernel cannot run BPMN processes.
To run the classic BPMN and `RunBpmn` compatibility tests, set `compatibility_root` as shown at the
[start of the compatibility guide](docs/contributing/workbench-compatibility-tests.md) before following
[Classic BPMN direct execution](docs/contributing/workbench-compatibility-tests.md#classic-bpmn-direct-execution).

Optional [managed external sign-in](extensions/Identity/src/Api/README.md)
adds OIDC connections, explicit deployment overrides, prospective preview and guarded link/session administration.
The [Studio module](extensions/Identity/studio/Elsa.Studio.Identity.ExternalAuthentication/README.md) consumes its
capability and public SDK. Integrator provisioning policies assign existing saved Elsa roles to new users;
subsequent sign-ins use those saved assignments.

## Run with Docker

The fastest way to try the stack is to [run the published images with Docker Compose](docker/compose/README.md#with-docker-compose),
without cloning or building the repositories. That guide includes macOS/Linux and Windows PowerShell commands.

This starts **Elsa.Workbench** (`http://localhost:13000`) and **Elsa Studio**
(`http://localhost:14000`) from the Docker Hub images `elsaworkflows/elsa-workbench` and
`elsaworkflows/elsa-studio` (SQLite, ephemeral). `elsa-studio` runs the Studio Essentials profile. The Studio app with every
module compiled in publishes as `elsaworkflows/elsa-studio-workbench` (see [Studio Docker](studio/docs/docker.md)). The [Docker quickstart](docker/compose/README.md)
covers this plus the build-from-source path with PostgreSQL, and explains the settings that wire
Studio to the server backend (`Studio__BackendBaseUrl`, the Elsa host management key, CORS). For the
full container/image reference (environment variables, mounts, persistence composition,
troubleshooting), see [docs/docker.md](docs/docker.md).
