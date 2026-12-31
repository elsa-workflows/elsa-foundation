import React from "react";
import { createRoot } from "react-dom/client";
import { flushSync } from "react-dom";
import { describe, expect, it } from "vitest";
import { AnonymousAuthProvider, AuthProvider, homeWidgetIds } from "@elsa-workflows/studio-sdk";
import { GetStartedWidget } from "../GetStartedWidget";
import type { GetStartedSnapshot } from "../getStartedSteps";
import { runStatusTone } from "../homeData";
import { registerWorkflowHome } from "../registerWorkflowHome";
import { authenticatedManager, stubApi } from "./testSupport";

const newInstallation = { definitionExists: false, runExists: false };

describe("Workflow Home", () => {
  it("completes Get started with a workflow and a run", () => {
    const api = stubApi();
    registerWorkflowHome(api);
    const getStarted = api.homeWidgets.list().find(widget => widget.id === homeWidgetIds.getStarted)!;
    expect(getStarted.isComplete?.({ definitionExists: true, runExists: false })).toBe(false);
    expect(getStarted.isComplete?.({ definitionExists: true, runExists: true })).toBe(true);
    expect(getStarted.isComplete?.(undefined)).toBe(false);
  });

  it.each([
    ["runs", "/runtime/", { definitionExists: true, runExists: undefined }],
    ["workflows", "/design/", { definitionExists: undefined, runExists: true }]
  ])("leaves out the steps of Get started that need forbidden %s", async (_, forbidden, snapshot) => {
    const api = stubApi();
    api.backend.http.getJson = async <T,>(url: string) => {
      if (url.startsWith(forbidden)) throw Object.assign(new Error("Forbidden"), { status: 403 });
      return [{ id: "any" }] as T;
    };
    registerWorkflowHome(api);
    const getStarted = api.homeWidgets.list().find(widget => widget.id === homeWidgetIds.getStarted)!;
    const loaded = await getStarted.load!({ signal: new AbortController().signal } as never);
    expect(loaded).toEqual(snapshot);
    expect(getStarted.isComplete?.(loaded)).toBe(true);
  });

  it("reports a failed check instead of taking it for a new installation", async () => {
    const api = stubApi();
    registerWorkflowHome(api);
    const getStarted = api.homeWidgets.list().find(widget => widget.id === homeWidgetIds.getStarted)!;
    await expect(getStarted.load!({ signal: new AbortController().signal } as never)).rejects.toThrow("missing");
  });

  it("maps run status to semantic tones", () => {
    expect(runStatusTone("Completed")).toBe("success");
    expect(runStatusTone("Faulted")).toBe("danger");
    expect(runStatusTone("Running")).toBe("info");
    expect(runStatusTone("Suspended")).toBe("warning");
    expect(runStatusTone(undefined)).toBe("neutral");
  });

  it("puts the button of Get started on the first open step", () => {
    const fresh = mount(<GetStarted snapshot={newInstallation} />);
    expect(fresh.querySelector('[aria-current="step"]')?.textContent).toContain("Create a workflow");
    expect(fresh.querySelector("a.studio-button")?.getAttribute("href")).toBe("/workflows/definitions?homeAction=create");
    fresh.unmount();

    const created = mount(<GetStarted snapshot={{ definitionExists: true, runExists: false }} />);
    expect(created.querySelector('[aria-current="step"]')?.textContent).toContain("Run it");
    expect(created.querySelector("a.studio-button")?.getAttribute("href")).toBe("/workflows/definitions");
    expect(created.linkTexts).toContain("Create another");
    created.unmount();
  });

  it.each([
    [["*:read"], false],
    [["workflows/design:*"], true]
  ])("offers creating a workflow with %j only when that allows it: %s", (permissions, offered) => {
    const host = mount(<AuthProvider manager={authenticatedManager({ permissions })}><GetStarted snapshot={newInstallation} /></AuthProvider>);
    expect(host.querySelector("a.studio-button") !== null).toBe(offered);
    expect(host.textContent?.includes("Creating a workflow requires workflow design access.")).toBe(!offered);
    host.unmount();
  });
});

function GetStarted({ snapshot }: { snapshot: GetStartedSnapshot }) {
  return <GetStartedWidget snapshot={snapshot} settings={undefined} size="full" />;
}

function mount(node: React.ReactElement) {
  const container = document.createElement("div");
  document.body.append(container);
  const root = createRoot(container);
  flushSync(() => root.render(<AnonymousAuthProvider>{node}</AnonymousAuthProvider>));
  return {
    textContent: container.textContent,
    linkTexts: [...container.querySelectorAll("a")].map(link => link.textContent ?? ""),
    querySelector: (selector: string) => container.querySelector(selector),
    unmount() {
      flushSync(() => root.unmount());
      container.remove();
    }
  };
}
