import React, { useEffect, useMemo, useState } from "react";
import { ShellFrame } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/shell/ShellFrame";
import { getStudioNavigation } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/navigation/studioNavigation";
import { SettingsRoute } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/settings/SettingsRoute";
import type { StudioNavigationContribution } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/sdk";
import { createNotificationController, type StudioNotificationController } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/sdk";
import { StudioDetailPage, StudioField, StudioPageSection } from "@elsa-workflows/studio-ui";
import { ToastHost } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/feedback/ToastHost";
import { observeFocusedContent } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/focusedContentVisibility";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import { isAppearanceMode, setAppearanceMode } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/appearance";

const searchParams = new URLSearchParams(window.location.search);
const appearance = searchParams.get("appearance");
const requestedPath = window.location.pathname.startsWith("/settings") ? window.location.pathname : "/settings/appearance";
const focusNotices = searchParams.has("focus-notices");
const nestedFocus = searchParams.has("nested-focus");
const largeFrame = searchParams.has("large-frame");
const shortFocus = searchParams.has("short-focus");
const saveBar = searchParams.has("save-bar");

function observeContent(element: HTMLDivElement | null) {
  return element ? observeFocusedContent(element) : undefined;
}

/** Isolated layout contract using the real shell, nested focus observers and notification controller. */
function FocusedSettingsFields({ controller }: { controller: StudioNotificationController }) {
  const supportingText = searchParams.get("supporting-text");
  const [invalid, setInvalid] = useState(supportingText === "error");
  const [saveError, setSaveError] = useState<string | null>(null);
  const fields = Array.from({ length: 12 }, (_, index) => <StudioField key={index} label={`Setting ${index + 1}`}
    description={supportingText && index === 11 ? "Use a readable name. Supporting instructions remain available while editing this field." : undefined}
    error={supportingText && invalid && index === 11 ? "This name is already in use. Choose a different name before saving." : undefined}
    errorRole="alert">
    {largeFrame && index === 0 ? <div style={{ minHeight: 350 }}><input defaultValue={`Draft ${index + 1}`} /></div>
      : nestedFocus && index === 11 ? <div style={{ paddingBlockEnd: 12 }}><input defaultValue={`Draft ${index + 1}`} /></div>
      : <input defaultValue={`Draft ${index + 1}`} />}
  </StudioField>);
  return <div ref={observeContent}>
    <button type="button" onMouseDown={event => event.preventDefault()} onClick={() => controller.api.notify({
      level: "error", title: "Persistent focus notice",
      message: "A deliberately wrapped notification exercises the real toast stack while the existing field retains keyboard focus and its unsaved value."
    })}>Show focus notice</button>
    {supportingText ? <button type="button" onMouseDown={event => event.preventDefault()} onClick={() => setInvalid(value => !value)}>
      {invalid ? "Show supporting instructions" : "Show field validation"}
    </button> : null}
    {shortFocus ? <>
      <div style={{ height: 32 }} aria-hidden="true" /><a href="#retained">Inline Settings link</a>
      <div style={{ height: 600 }} aria-hidden="true" />
    </> : nestedFocus ? <>
      <div style={{ height: 240 }} aria-hidden="true" />
      <div data-nested-focus-port style={{ height: 260, overflowY: "auto" }}>{fields}</div>
      <div style={{ height: 400 }} aria-hidden="true" />
    </> : saveBar ? <StudioDetailPage title="Item" subject="item" save={{ dirty: true, saving: false, error: saveError,
      onSave: () => setSaveError("The settings could not be saved. Check your connection and try again."), onDiscard: () => setSaveError(null) }}>
      <StudioPageSection title="Details">{fields}</StudioPageSection>
    </StudioDetailPage> : fields}
  </div>;
}

const moduleNavigation: StudioNavigationContribution[] = [
  { id: "home", label: "Home", path: "/dashboard", order: 10, placement: "home" },
  { id: "workflows", label: "Workflows", path: "/workflows/definitions", order: 20, placement: "build" },
  { id: "workflows-runs", label: "Runs", path: "/workflows/instances", order: 10, placement: "operate" },
  { id: "workflows-executables", label: "Executables", path: "/workflows/executables", order: 10, placement: "build" },
  { id: "feature-management", label: "Features", path: "/features", order: 40, placement: "admin" }
];

export function SettingsFixture() {
  setAppearanceMode(isAppearanceMode(appearance) ? appearance : "light");
  const navigation = getStudioNavigation(moduleNavigation);
  const [path, setPath] = useState(requestedPath);
  const notifications = useMemo(() => createNotificationController(), []);

  useEffect(() => {
    const onPopState = () => {
      const next = window.location.pathname.startsWith("/settings") ? window.location.pathname : "/settings/appearance";
      setPath(next);
    };
    window.addEventListener("popstate", onPopState);
    return () => window.removeEventListener("popstate", onPopState);
  }, []);

  const navigate = (nextPath: string) => {
    window.history.pushState({}, "", `${nextPath}${window.location.search}`);
    setPath(nextPath);
  };

  return (
    <ShellFrame
      navigation={navigation}
      panels={shortFocus ? [{ id: "fixture-dock", title: "Diagnostics", component: () => <p>Dock content</p> }] : []}
      path={path}
      title="Settings"
      onNavigate={navigate}
      toastHost={focusNotices ? <ToastHost controller={notifications} navigate={navigate} /> : undefined}
    >
      <SettingsRoute
        path={path}
        navigation={navigation}
        renderSection={section => (
          <section style={saveBar ? undefined : { padding: 8 }}>
            <h2>{section.label}</h2>
            {focusNotices ? <FocusedSettingsFields controller={notifications} /> : <p>{section.path} host page.</p>}
          </section>
        )}
      />
    </ShellFrame>
  );
}
