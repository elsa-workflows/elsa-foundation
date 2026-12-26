# Elsa Foundation Studio architecture tour

Elsa Foundation Studio is a modular React/Vite single-page application hosted by ASP.NET Core. The host composes backend features with CShells, discovers frontend module manifests from the active shell, and loads each accepted module as same-origin CSS and ESM. Modules register typed Contributions into host- or module-owned Slots through the Studio SDK.

This document is the canonical repository orientation guide. Follow the source links in the section you are investigating; the linked code remains authoritative for implementation details.

## System map

```mermaid
flowchart LR
    B["Browser"] -->|"GET /studio-runtime.js"| H["ASP.NET Core Studio host"]
    B -->|"GET /_elsa/studio/modules"| S["Active CShell"]
    H --> S
    S --> M["Module manifest contributors"]
    B -->|"CSS + ESM import"| L["React module loader"]
    M --> L
    L --> R["Studio SDK Slot registries"]
    R --> U["Shell routes, navigation, dashboard, panels, and editors"]
    B -->|"api.host"| H
    B -->|"api.backend"| E["Elsa backend"]
    H -->|"server-side management bridge"| E
```

## Host and shell

[`Elsa.Studio.Workbench.Host`](../src/apps/Elsa.Studio.Workbench.Host/Program.cs) compiles in every Studio module for development.
[`Elsa.Studio.Foundation.Host`](../src/apps/Elsa.Studio.Foundation.Host/README.md) is the bare shell and loads add-ons from Nuplane.
The [Essentials Docker profile](../docker/profiles/essentials/README.md) supplies the curated Studio packages and shell configuration.
Each host's `Program.cs` names its in-box modules and calls
[`Elsa.Studio.Hosting.Distribution`](../src/essentials/Elsa.Studio.Hosting.Distribution/README.md), which composes the public
APIs of [`Elsa.Studio.Hosting`](../src/essentials/Elsa.Studio.Hosting), Backends and Nuplane administration.
Reusable Hosting code:

- builds the ASP.NET Core host;
- loads the selected shell from application-owned configuration, such as the Workbench host's [`shells.json`](../src/apps/Elsa.Studio.Workbench.Host/shells.json);
- registers CShells and discovers selected feature assemblies;
- exposes browser runtime configuration at `/studio-runtime.js`;
- maps core Studio APIs, active-shell APIs, CShell endpoints and static assets; and
- falls back to `studio/index.html` for SPA deep links.

Hosting also owns the prebuilt standard browser payload under `/studio`, its Client source tree and
the StudioSdk facade. The shared UI kit is its own package, [`ui`](../ui/README.md). Web carries no second shell source or payload. The React entry point is
[`main.tsx`](../src/essentials/Elsa.Studio.Hosting/Client/src/main.tsx). [`App.tsx`](../src/essentials/Elsa.Studio.Hosting/Client/src/app/App.tsx) owns shell boot, authentication gating, manifest loading, client-side route selection, the host frame, and host-owned pages.

CShells controls which backend features are active for a shell. Web additionally composes Nuplane package
loading and package-asset endpoints; base Hosting has no Nuplane dependency. Nuplane can load additional packaged feature assemblies and refresh the runtime catalog. Enabling a feature makes its services, endpoints, and manifest contributors available; it does not automatically require that feature to contribute every kind of UI.

## Modules, manifests, and Contributions

A Studio module crosses two related boundaries:

1. A backend CShells feature registers services and endpoints and may contribute a [`StudioModuleManifest`](../src/essentials/Elsa.Studio.Core/Models/StudioModuleManifest.cs) through [`OnStudioModuleManifestsCollecting`](../src/essentials/Elsa.Studio.Core/Events/OnStudioModuleManifestsCollecting.cs).
2. The manifest points to frontend CSS and an ESM entry whose exported `register(api)` function adds Contributions to Studio SDK registries.

[`StudioModuleManifestProvider`](../src/essentials/Elsa.Studio.Api/Services/StudioModuleManifestProvider.cs) collects manifests from the active shell, sorts them deterministically, filters host-disabled modules and modules whose owning feature is inactive, and reports diagnostics. [`ActiveShellStudioApiEndpoint`](../src/essentials/Elsa.Studio.Hosting/ActiveShellStudioApiEndpoint.cs) exposes the boot manifest at `GET /_elsa/studio/modules` and the inspection-oriented registry at `GET /_elsa/studio/module-registry`.

In the browser, [`loader.ts`](../src/essentials/Elsa.Studio.Hosting/Client/src/app/loader.ts) checks host and SDK version compatibility, loads versioned styles, imports each ESM entry, and invokes `register(api)`. [`registry.ts`](../src/essentials/Elsa.Studio.Hosting/Client/src/app/registry.ts) creates the host and backend endpoint contexts plus the Slot registries defined by the [`ElsaStudioModuleApi`](../src/essentials/Elsa.Studio.Hosting/Client/src/sdk/index.ts).

Slots define accepted Contribution shapes, ownership, ordering, and local admission rules. Module Policy and Host Policy can further restrict availability. A representative full-stack path is the [Weather Forecast feature](../../modules/Samples.WeatherForecast/studio/Elsa.Studio.Samples.WeatherForecast/WeatherForecastStudioFeature.cs) (whose `[StudioModule]` attribute declares the module manifest declaratively) and its frontend [`register` function](../../modules/Samples.WeatherForecast/studio/Elsa.Studio.Samples.WeatherForecast/Client/src/module.tsx).

The domain vocabulary and governance model are maintained in [`CONTEXT.md`](../CONTEXT.md) and [ADR 0001](adr/0001-use-slots-and-contributions-for-studio-extensibility.md).

## Routing and navigation

Studio routing is client-side and registry-driven. ASP.NET Core serves the SPA fallback for browser deep links, while [`App.tsx`](../src/essentials/Elsa.Studio.Hosting/Client/src/app/App.tsx) tracks `window.location`, uses the History API, and selects a route Contribution for the current path.

The host owns a small set of shell-level pages such as Dashboard, module management, package feeds, and diagnostics. Modules add their routed UI through `api.routes` and add discoverability independently through `api.navigation`. A route therefore does not appear in navigation unless a navigation Contribution points to it. Feature-area Contributions can group owned routes and navigation without changing route ownership.

Route order and navigation order are deterministic. Contribution order and stable fallback keys, rather than module load order, decide presentation.

## API boundaries

The module API exposes two endpoint contexts:

- `api.host` targets the Studio origin. It is used for Studio-owned surfaces such as module discovery, module and feature management, Studio diagnostics, and server-side bridge endpoints.
- `api.backend` targets the browser-facing `Studio:BackendBaseUrl`, surfaced without secrets through [`StudioRuntimeScript`](../src/essentials/Elsa.Studio.Hosting/StudioRuntimeScript.cs) and read by [`runtime.ts`](../src/essentials/Elsa.Studio.Hosting/Client/src/app/runtime.ts). When no backend URL is configured, it resolves to the Studio origin. Server-side authentication and privileged relays use `Studio:BackendServerBaseUrl`, falling back to `Studio:BackendBaseUrl` for single-URL deployments.

Workflow, Secrets, and other Elsa-domain modules normally call their backend APIs through `api.backend`. Studio administration calls Studio-owned endpoints through `api.host`. Privileged backend host-control operations go through [`StudioBackendManagementBridge`](../src/essentials/Elsa.Studio.Hosting/StudioBackendManagementBridge.cs) or its related relays: the browser sends only the user credential, and Studio attaches the server-side management key on the Studio-to-backend call. The management key is never emitted in `/studio-runtime.js`.

A module can relay its own backend surface under the same bridge: the shared pieces — `StudioBackendManagementOptions`, the bridge route group, the fail-closed `StudioBackendReadClient` probe and the `RequireStudioBridgePermission` authorization seam — are public in [`Elsa.Studio.Api`](../src/essentials/Elsa.Studio.Api), and the optional [Extension Builder module](../../modules/ExtensionBuilder/studio/Elsa.Studio.ExtensionBuilder/StudioExtensionBuilderBridge.cs) is the reference: its shell feature maps the relay under `/_elsa/studio/backend-management/extension-builder`, so a Studio without the feature has none of those routes.

Feature-owned APIs remain responsible for mapping and protecting their own server endpoints. Choosing `api.host` or `api.backend` establishes the destination and transport context; it is not an authorization decision.

## Authentication and authorization

Authentication is opt-in through `Studio:Auth:Enabled`.

When authentication is enabled:

1. [`studioAuth.tsx`](../src/essentials/Elsa.Studio.Hosting/Client/src/app/auth/studioAuth.tsx) creates one provider manager against the configured backend and gates the whole shell with `RequireAuth`.
2. [`backend.ts`](../src/essentials/Elsa.Studio.Hosting/Client/src/auth/backend.ts) negotiates the backend identity bootstrap and capabilities endpoints and drives the redirect/session/token flow.
3. Host and backend HTTP clients attach the user bearer and perform one refresh-and-retry on a `401`; SignalR connections use the same user token through an access-token factory. The transport is implemented in [`http.ts`](../src/essentials/Elsa.Studio.Hosting/Client/src/auth/transport/http.ts).
4. [`StudioBridgeAuth`](../src/essentials/Elsa.Studio.Hosting/StudioBridgeAuth.cs) validates browser bearers against the backend session endpoint and applies named read/manage permission policies to Studio host-control APIs. A missing or invalid session yields `401`; an authenticated user without a required permission yields `403`.

When authentication is disabled, the development/demo shell boots anonymously and Studio bridge policies intentionally allow anonymous access.

Protection is endpoint-specific. The client authentication boundary prevents unauthenticated users from rendering the enabled shell, and host-control APIs enforce server-side policies. Static assets, `/studio-runtime.js`, the SPA fallback, and the active-shell manifest endpoints do not currently carry an explicit authorization policy. Backend and module endpoints must enforce their own authorization; hiding a route, navigation item, or control in the UI is never a security boundary.

The provider-neutral, two-plane auth direction is recorded separately in the [authentication architecture ADR](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/studio/specs/002-auth-system/adr/0001-auth-architecture.md). That ADR describes the broader foundation strategy; the files linked above describe the protection currently implemented in this Studio host.

## Dashboard Slot and admission

Dashboard is the host-owned `studio.dashboard.widgets` Slot. It accepts workspace-summary Contributions that help a user understand what to know or do next.

A Dashboard Contribution should be admitted only when it:

- provides clear workspace-summary or next-action value;
- is relevant in the current user, tenant, feature, module, and runtime context;
- fits the Dashboard Slot rather than diagnostics, module administration, or a dedicated routed workbench;
- satisfies the Slot Owner's shape and ordering rules; and
- remains available after Module Policy and Host Policy are applied.

Accepted Contributions are ordered by explicit `order` and stable fallback values, never by module load order. Modules may contribute zero, one, or multiple Home widgets. Widget Contributions are optional, and there is no one-widget-per-module rule. Home and its widget area belong to the shell (`Elsa.Studio.Hosting`), so every Studio flavor has them; the shell renders a valid empty state when no widgets are registered. The Dashboard module adds saved dashboards and questions and does not replace Home.

See [ADR 0004](adr/0004-keep-dashboard-and-diagnostics-as-separate-slots.md) for the boundary between Dashboard summaries and Diagnostics signals.

## Where to go next

- To build or extend a module, start with the [SDK contract](../src/essentials/Elsa.Studio.Hosting/Client/src/sdk/index.ts) and a representative module close to the required shape.
- To change shell composition or package loading, start with [`DistributionHostingExtensions.cs`](../src/essentials/Elsa.Studio.Hosting.Distribution/DistributionHostingExtensions.cs), the Workbench [`Program.cs`](../src/apps/Elsa.Studio.Workbench.Host/Program.cs), [`shells.json`](../src/apps/Elsa.Studio.Workbench.Host/shells.json), and [`loader.ts`](../src/essentials/Elsa.Studio.Hosting/Client/src/app/loader.ts).
- To change navigation or routes, start with [`registry.ts`](../src/essentials/Elsa.Studio.Hosting/Client/src/app/registry.ts) and [`App.tsx`](../src/essentials/Elsa.Studio.Hosting/Client/src/app/App.tsx).
- To change API transport or authentication, start with [`runtime.ts`](../src/essentials/Elsa.Studio.Hosting/Client/src/app/runtime.ts), [`studioAuth.tsx`](../src/essentials/Elsa.Studio.Hosting/Client/src/app/auth/studioAuth.tsx), and [`StudioBridgeAuth.cs`](../src/essentials/Elsa.Studio.Hosting/StudioBridgeAuth.cs).
