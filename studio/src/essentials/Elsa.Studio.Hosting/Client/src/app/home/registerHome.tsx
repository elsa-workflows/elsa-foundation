import React, { Suspense } from "react";
import { House } from "lucide-react";
import { lazyComponent, preloadWhenIdle, type ElsaStudioModuleApi, type StudioRouteComponentProps } from "@elsa-workflows/studio-sdk";

const HomePage = lazyComponent(() => import("./HomePage").then(module => ({ default: module.HomePage })));

/** The paths the shell serves Home at. `/` is the landing page; the others keep older links working. */
export const homePaths = ["/", "/dashboard", "/overview"] as const;

/**
 * Registers the shell's Home: the main navigation entry and its routes. Every Studio flavor has it; modules add
 * content through `api.homeWidgets` (via `registerHomeWidget`) and `api.homeActions`.
 */
export function registerHome(api: ElsaStudioModuleApi) {
  const component = ({ navigate }: StudioRouteComponentProps) => (
    <Suspense fallback={<section className="studio-page home-page"><div role="status">Loading Home…</div></section>}>
      <HomePage api={api} navigate={navigate} />
    </Suspense>
  );
  api.navigation.add({ id: "home", label: "Home", path: "/dashboard", order: 10, icon: House, placement: "home" });
  for (const path of homePaths) api.routes.add({ id: `home:${path}`, label: "Home", path, component });
  preloadWhenIdle(HomePage);
}
