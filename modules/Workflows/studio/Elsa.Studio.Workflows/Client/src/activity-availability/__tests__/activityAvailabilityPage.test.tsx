import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createEndpointContext } from "@elsa-workflows/studio-sdk";
import { afterEach, expect, it, vi } from "vitest";
import { activityDesignKeys } from "../../activity-definitions/activityDesignApi";
import { ActivityAvailabilityPage } from "../ActivityAvailabilityPage";

const auth = vi.hoisted(() => ({ permissions: undefined as string[] | undefined }));
vi.mock("@elsa-workflows/studio-sdk", async original => {
  const sdk = await original<typeof import("@elsa-workflows/studio-sdk")>();
  return { ...sdk, useMay: () => (permission: string) => sdk.sessionMay(auth.permissions && { ...sdk.anonymousAuthSession, status: "authenticated", permissions: auth.permissions }, permission) };
});

let unmount: () => void;
afterEach(() => unmount());

function render(permission: string) {
  auth.permissions = [permission];
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  client.setQueryData(activityDesignKeys.availabilitySettings, { scope: "host-default", mode: "AllExcept", rules: { activityTypes: [], sets: ["Removed set"] } });
  client.setQueryData(activityDesignKeys.availabilityDiagnostics, {
    items: [
      { activityDefinitionId: "write", activityTypeKey: "Elsa.WriteLine", displayName: "Write line", category: "Console", state: "Available", layer: "Catalog", referenceKind: "ActivityType" },
      { state: "UnresolvedReference", layer: "ManagementSettings", referenceKind: "ActivitySet", referenceName: "Removed set", reason: "Set not found." }
    ],
    sets: [{ name: "Core", activityTypeKeys: ["Elsa.WriteLine"] }]
  });
  client.setQueryData([...activityDesignKeys.catalog, "All"], { activities: [] });
  const host = document.body.appendChild(document.createElement("div"));
  const root = createRoot(host);
  flushSync(() => root.render(<QueryClientProvider client={client}><ActivityAvailabilityPage context={createEndpointContext("http://api.test")} /></QueryClientProvider>));
  unmount = () => { flushSync(() => root.unmount()); host.remove(); };
  const usable = [...host.querySelectorAll<HTMLInputElement>("input:enabled")].map(input => input.getAttribute("aria-label") ?? input.closest("label")?.textContent);
  return { host, usable, buttons: () => [...host.querySelectorAll("button")].map(button => button.textContent) };
}

it("lets a user who may only read search the choices, but not change them", () => {
  const { usable, buttons } = render("activities/design:read");
  expect(usable).toEqual(["Search activities", "Show only unavailable"]);
  expect(buttons()).not.toEqual(expect.arrayContaining(["Save"]));
  expect(buttons()).not.toEqual(expect.arrayContaining(["Remove"]));
});

it("lets a user with the permission to manage activities change the choices", () => {
  const { host, usable, buttons } = render("activities/design:manage");
  expect(usable).toEqual(expect.arrayContaining(["Core (1)", "Write line"]));
  expect(buttons()).toEqual(expect.arrayContaining(["Discard", "Save", "Remove"]));
  expect(host.querySelector(".studio-save-bar.studio-sticky-action-bar")).not.toBeNull();
  const saveButton = () => [...host.querySelectorAll("button")].find(button => button.textContent === "Save")!;
  expect(saveButton().getAttribute("aria-disabled")).toBe("true");
  expect(host.querySelector<HTMLButtonElement>('button[aria-label="Details of Write line"]')?.dataset.variant).toBe("ghost");

  const writeLine = [...host.querySelectorAll<HTMLInputElement>("input[type='checkbox']")]
    .find(input => input.closest("label")?.textContent?.includes("Write line"))!;
  flushSync(() => writeLine.click());
  expect(saveButton().getAttribute("aria-disabled")).toBe("false");
  expect(host.textContent).toContain("You have unsaved changes.");
});
