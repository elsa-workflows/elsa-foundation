import React from "react";
import { UserMenu } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/components/UserMenu";
import { DialogHost } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/feedback/DialogHost";
import { ShellFrame } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/shell/ShellFrame";
import { getStudioNavigation } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/navigation/studioNavigation";
import { StudioAuthBoundary, createStudioAuthManager } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/auth/studioAuth";
import { WeaverLauncher } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/weaver/WeaverLauncher";
import type { WeaverSessionIndicatorSession } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/weaver/WeaverSessionIndicator";
import type { StudioNavigationContribution } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/sdk";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import { setAppearanceMode } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/appearance";

const fixtureQuery = new URLSearchParams(window.location.search);
const dark = fixtureQuery.get("theme") === "dark";
const weaverVariant = fixtureQuery.get("weaver") ?? "0";
const showWeaver = weaverVariant !== "0";
const showAccount = fixtureQuery.get("account") !== "off";
const weaverSessions: WeaverSessionIndicatorSession[] = weaverVariant === "dense"
  ? [
      {
        id: "active",
        title: "Workflow review",
        status: "active",
        pendingProposals: 3,
        pendingArtifacts: 2,
        pendingPrompts: 1,
        childSessions: [{ id: "child-waiting", title: "Waiting child", status: "waiting" }]
      },
      { id: "waiting", title: "Waiting for input", status: "waiting" },
      { id: "blocked", title: "Blocked run", status: "blocked" },
      { id: "failed", title: "Failed run", status: "failed" }
    ]
  : showWeaver
    ? [
        { id: "active", title: "Workflow review", status: "active", pendingProposals: 2 },
        { id: "waiting", title: "Waiting for input", status: "waiting" }
      ]
    : [];

const moduleNavigation: StudioNavigationContribution[] = [
  { id: "home", label: "Home", path: "/dashboard", order: 10, placement: "home" },
  { id: "workflows", label: "Workflows", path: "/workflows/definitions", order: 20, placement: "build" }
];

// The shell's real sign-in wiring against this origin; the spec answers `/_elsa/identity/*` itself.
const authManager = createStudioAuthManager({ auth: { enabled: fixtureQuery.get("auth") !== "off" } }, window.location.origin);

export function UserMenuFixture() {
  const [weaverOpen, setWeaverOpen] = React.useState(false);
  setAppearanceMode(dark ? "dark" : "light");

  return (
    <StudioAuthBoundary manager={authManager}>
      <ShellFrame
        assistantAction={showWeaver ? <WeaverLauncher open={weaverOpen} sessions={weaverSessions} onClick={() => setWeaverOpen(open => !open)} /> : undefined}
        accountAction={showAccount ? <UserMenu /> : undefined}
        navigation={getStudioNavigation(moduleNavigation)}
        panels={[]}
        path="/dashboard"
        title="Home"
        onNavigate={() => {}}
      >
        <section style={{ padding: 8 }}>Home content</section>
      </ShellFrame>
      <DialogHost />
    </StudioAuthBoundary>
  );
}
