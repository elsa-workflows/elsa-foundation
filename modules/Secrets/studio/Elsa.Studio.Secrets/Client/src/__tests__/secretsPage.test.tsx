import React, { useState } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioHttpError, reviewStudioNavigation, settleStudioNavigationReview, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { SecretEditorPage } from "../SecretEditorPage";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { SecretsPage } from "../SecretsPage";

const auth = vi.hoisted(() => ({ permissions: undefined as string[] | undefined }));
vi.mock("@elsa-workflows/studio-sdk", async original => {
  const sdk = await original<typeof import("@elsa-workflows/studio-sdk")>();
  return { ...sdk, useMay: () => (permission: string) => sdk.sessionMay(auth.permissions && { ...sdk.anonymousAuthSession, status: "authenticated", permissions: auth.permissions }, permission) };
});

const notifications = { notify: vi.fn((_input: { level: string; title: string; message?: string }) => ({ id: "test", update() {}, dismiss() {} })), track: <T,>(work: Promise<T>) => work };
const cleanup = new Set<() => void>();
const clipboardDescriptor = Object.getOwnPropertyDescriptor(navigator, "clipboard");
afterEach(() => {
  auth.permissions = undefined;
  notifications.notify.mockClear();
  for (const dispose of cleanup) dispose();
  window.history.replaceState(null, "", "/security/secrets");
  if (clipboardDescriptor) Object.defineProperty(navigator, "clipboard", clipboardDescriptor);
  else Reflect.deleteProperty(navigator, "clipboard");
});

describe("secrets page", () => {
  it.each([
    { permissions: ["secrets:read"], create: false, actions: null },
    { permissions: ["secrets:read", "secrets:write"], create: true, actions: null },
    { permissions: ["secrets:read", "secrets:test"], create: false, actions: ["Test"] },
    { permissions: ["secrets:read", "secrets:delete"], create: false, actions: ["Revoke", "Delete"] },
    { permissions: ["secrets:*"], create: true, actions: ["Rotate", "Test", "Revoke", "Delete"] }
  ])("offers what $permissions allow", async ({ permissions, create, actions }) => {
    auth.permissions = permissions;
    const { container } = render();
    await waitForText(container, "Payments API");
    expect(container.querySelector(".studio-page-header button[data-variant='primary']") !== null).toBe(create);
    const menu = container.querySelector<HTMLButtonElement>("tbody [aria-haspopup=menu]");
    if (menu) flushSync(() => menu.click());
    expect(menu && [...document.querySelectorAll("[role=menuitem]")].map(item => item.textContent)).toEqual(actions);
  });

  it("places Create in the header as its only filled primary action", async () => {
    const { container } = render();
    await waitForText(container, "Payments API");

    const header = container.querySelector<HTMLElement>(".studio-page-header")!;
    const create = header.querySelector<HTMLButtonElement>("button[data-variant='primary']");
    expect(create?.textContent).toContain("New secret");
    expect(header.querySelectorAll("button[data-variant='primary']")).toHaveLength(1);
  });

  it("keeps Edit direct and exposes secondary operations in a keyboard accessible menu", async () => {
    const { container } = render();
    await waitForText(container, "Payments API");

    const row = container.querySelector<HTMLButtonElement>("a[data-secret-open='payments.api']")?.closest("tr");
    expect(row).not.toBeNull();
    expect(row?.querySelector("a[data-secret-open='payments.api']")).not.toBeNull();
    expect(row?.querySelector("button[aria-label='Rotate payments.api']")).toBeNull();

    const trigger = row?.querySelector<HTMLButtonElement>("button[aria-label='Actions for payments.api']");
    expect(trigger).not.toBeNull();
    if (!trigger) return;

    trigger.getBoundingClientRect = () => ({ left: 20, right: 52, top: 20, bottom: 52, width: 32, height: 32 } as DOMRect);
    flushSync(() => {
      trigger.focus();
      trigger.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true, cancelable: true }));
    });
    await waitFor(() => document.body.querySelector("[role='menu']") !== null);

    const menu = document.body.querySelector<HTMLElement>("[role='menu']")!;
    const items = [...menu.querySelectorAll<HTMLElement>("[role='menuitem']")];
    expect(items.map(item => item.textContent?.trim())).toEqual(["Rotate", "Test", "Revoke", "Delete"]);
    expect(items.slice(2).map(item => item.dataset.destructive)).toEqual(["true", "true"]);
    expect(menu.querySelector("[role='separator']")).not.toBeNull();
    expect(document.activeElement).toBe(items[0]);

    flushSync(() => items[0].dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true })));
    await waitFor(() => document.body.querySelector("[role='menu']") === null);
    expect(document.activeElement).toBe(trigger);
  });

  it("preserves revoked and deleted operation gates in the secondary menu", async () => {
    const { container } = render({ getItems: () => [
      paymentSecret({ status: "revoked" }),
      secret({ id: "deleted", name: "deleted.api", displayName: "Deleted API", status: "deleted" })
    ] });
    await waitForText(container, "Deleted API");

    const revokedMenu = await openSecretMenu(container, "payments.api");
    expect(menuItem(revokedMenu, "Rotate").disabled).toBe(false);
    expect(menuItem(revokedMenu, "Test").disabled).toBe(false);
    expect(menuItem(revokedMenu, "Revoke").disabled).toBe(true);
    expect(menuItem(revokedMenu, "Delete").disabled).toBe(false);
    flushSync(() => menuItem(revokedMenu, "Rotate").dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true })));
    await waitFor(() => document.body.querySelector("[role='menu']") === null);

    const deletedMenu = await openSecretMenu(container, "deleted.api");
    expect([...deletedMenu.querySelectorAll<HTMLButtonElement>("[role='menuitem']")].every(item => item.disabled)).toBe(true);
  });

  it("opens the secret on its own page, discards edits and returns to the same row", async () => {
    const putJson = vi.fn(); const { container } = render({ putJson });
    await waitForText(container, "Payments API");
    await openEditor(container);
    expect(container.querySelector("table")).toBeNull();
    expect(window.location.pathname).toBe("/security/secrets/payments.api/edit");
    flushSync(() => change(container.querySelector<HTMLInputElement>(".studio-detail-page form input")!, "Unsaved edit"));
    clickButton(container, "Discard");
    await waitFor(() => container.querySelector<HTMLInputElement>(".studio-detail-page form input")?.value === "Payments API");
    await returnToList(container);
    await waitForText(container, "Payments API");
    expect(container.querySelector(".studio-detail-page")).toBeNull();
    await waitFor(() => document.activeElement?.getAttribute("data-secret-open") === "payments.api");
    expect(putJson).not.toHaveBeenCalled();
    await openEditor(container);
    expect(container.querySelector<HTMLInputElement>(".studio-detail-page form input")?.value).toBe("Payments API");
  });

  it("stays on the page after saving and shows the change in the list", async () => {
    let current = paymentSecret();
    const putJson = vi.fn(async (_url: string, request: { displayName: string; description: string }) => {
      current = paymentSecret(request);
      return current;
    });
    const { container } = render({ getItems: () => [current], putJson });
    await waitForText(container, "Payments API");
    await openEditor(container);
    flushSync(() => change(container.querySelector<HTMLInputElement>(".studio-detail-page form input")!, "Updated payments"));
    clickButton(container, "Save");
    await waitFor(() => notifications.notify.mock.calls.some(([input]) => input.title === "Secret saved."));
    await waitFor(() => container.querySelector("h2")?.textContent === "Updated payments");
    expect(container.querySelector("[role=status]")?.textContent).not.toContain("unsaved");
    await returnToList(container);
    await waitFor(() => container.querySelector("table")?.textContent?.includes("Updated payments") === true);
    await waitFor(() => document.activeElement?.getAttribute("data-secret-open") === "payments.api");
    expect(putJson).toHaveBeenCalledWith("/secrets/payments.api", { displayName: "Updated payments", description: "Token for payment provider" });
  });

  it("shows the saved text in a list on another tab that was read before the save", async () => {
    let current = paymentSecret();
    let finishSave!: () => void;
    let answerOldRead: (() => void) | undefined;
    const putJson = vi.fn(async () => {
      await new Promise<void>(resolve => { finishSave = resolve; });
      return current = paymentSecret({ displayName: "Renamed API" });
    });
    let holdReads = false;
    const { container, setVisible, openSecondList, listRequests } = render({ putJson, getItems: () => {
      const items = [current];
      return holdReads ? new Promise(resolve => { answerOldRead = () => resolve(items); }) : items;
    } });
    await waitForText(container, "Payments API");
    await openEditor(container);
    flushSync(() => change(container.querySelector<HTMLInputElement>(".studio-detail-page form input")!, "Renamed API"));
    clickButton(container, "Save");
    await waitFor(() => putJson.mock.calls.length === 1);
    holdReads = true;
    setVisible(false);
    openSecondList();
    await waitFor(() => answerOldRead !== undefined);
    const reads = listRequests.length;
    holdReads = false;
    finishSave();
    await waitFor(() => listRequests.length > reads);
    answerOldRead!();
    await waitFor(() => container.querySelector("a[data-secret-open]")?.textContent === "Renamed API");
  });

  it("does not take the focus from the search field when the opened secret appears later", async () => {
    window.history.replaceState(null, "", "/security/secrets?focusSecret=payments.api");
    let finish!: (items: unknown[]) => void;
    const { container } = render({ getItems: () => new Promise(resolve => { finish = resolve; }) });
    await waitFor(() => !!finish);
    const search = container.querySelector<HTMLInputElement>("input[aria-label='Search secrets']")!;
    search.focus();
    finish([paymentSecret()]);
    await waitForText(container, "Payments API");
    expect(document.activeElement).toBe(search);
  });

  it("shows a change made elsewhere after a refresh, not as an unsaved edit", async () => {
    let current = paymentSecret();
    const { container } = render({ getItems: () => [current], getSecret: () => current });
    await waitForText(container, "Payments API");
    await openEditor(container);
    current = paymentSecret({ displayName: "Renamed elsewhere" });
    await waitFor(() => container.querySelector(".studio-detail-page") === document.activeElement);
    container.querySelector<HTMLButtonElement>('button[aria-label="Refresh secret"]')!.click();
    await waitFor(() => container.querySelector<HTMLInputElement>(".studio-detail-page form input")?.value === "Renamed elsewhere");
    expect(container.textContent).not.toContain("You have unsaved changes.");
  });

  it("keeps existing material and immutable metadata read-only in named sections", async () => {
    const { container } = render({ getItems: () => [paymentSecret({ scope: "module.payments", tags: ["billing"], expiresAt: "2026-12-31T00:00:00Z" })] });
    await waitForText(container, "Payments API"); await openEditor(container);
    const scope = [...container.querySelectorAll<HTMLInputElement>("input")].find(i => i.readOnly)!;
    expect(scope.value).toBe("module.payments");
    expect(document.getElementById(scope.getAttribute("aria-describedby")!)?.textContent).toContain("Scope does not grant access");
    expect(container.querySelector("form")?.textContent).toContain("existing value stays hidden");
    expect(container.querySelector("input[type=password]")).toBeNull();
    expect(container.querySelector("details")).toBeNull();
  });

  it("waits for a pending save before allowing dismissal", async () => {
    let finishSave!: (value: unknown) => void;
    const putJson = vi.fn(() => new Promise(resolve => { finishSave = resolve; }));
    const { container } = render({ putJson });
    await waitForText(container, "Payments API");
    await openEditor(container);
    flushSync(() => change(container.querySelector<HTMLInputElement>(".studio-detail-page form input")!, "Pending save"));
    clickButton(container, "Save");
    await waitFor(() => putJson.mock.calls.length === 1);
    const editor = container.querySelector<HTMLElement>(".studio-detail-page")!;
    flushSync(() => editor.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    expect(container.querySelector(".studio-detail-page")).toBe(editor);
    clickButton(editor, "Secrets");
    expect(container.querySelector(".studio-detail-page")).toBe(editor);
    finishSave(paymentSecret());
    await waitFor(() => notifications.notify.mock.calls.some(([input]) => input.title === "Secret saved."));
    expect(container.querySelector(".studio-detail-page")).not.toBeNull();
  });

  it("keeps the edits after a failed save for retry", async () => {
    const putJson = vi.fn().mockRejectedValueOnce(new Error("Metadata save unavailable.")).mockResolvedValue(paymentSecret());
    const { container } = render({ putJson });
    await waitForText(container, "Payments API");
    await openEditor(container);
    flushSync(() => change(container.querySelector<HTMLInputElement>(".studio-detail-page form input")!, "Retry payments"));
    clickButton(container, "Save");
    await waitForText(container, "Metadata save unavailable.");
    const editor = container.querySelector<HTMLElement>(".studio-detail-page")!;
    expect(editor).not.toBeNull();
    expect(editor.querySelector("[role=alert]")?.textContent).toContain("Metadata save unavailable.");
    expect(editor.querySelector<HTMLInputElement>(".studio-detail-page form input")?.value).toBe("Retry payments");
    clickButton(container, "Save");
    await waitFor(() => notifications.notify.mock.calls.some(([input]) => input.title === "Secret saved."));
    expect(container.querySelector(".studio-detail-page")).not.toBeNull();
    expect(putJson).toHaveBeenCalledTimes(2);
  });

  it("toasts successful tests once and leaves failed test results inline", async () => {
    const postJson = vi.fn().mockResolvedValueOnce({ succeeded: true, code: "resolved", message: "Secret resolved successfully." })
      .mockResolvedValueOnce({ succeeded: false, code: "unavailable", message: "Provider unavailable." });
    const { container } = render({ postJson });
    await waitForText(container, "Payments API");
    await clickSecretAction(container, "payments.api", "Test");
    await waitFor(() => notifications.notify.mock.calls.length === 1);
    expect(notifications.notify).toHaveBeenCalledWith({ level: "success", title: "Secret test succeeded.", message: "(resolved): Secret resolved successfully." });
    expect(container.querySelector('[role="alert"]')).toBeNull();
    await clickSecretAction(container, "payments.api", "Test");
    await waitForText(container, "Payments API: test failed (unavailable): Provider unavailable.");
    expect(container.querySelector('[role="alert"]')?.textContent).toContain("Provider unavailable.");
    expect(notifications.notify).toHaveBeenCalledTimes(1);
    flushSync(() => container.querySelector<HTMLButtonElement>('button[aria-label="Dismiss error"]')!.click());
    expect(container.querySelector('[role="alert"]')).toBeNull();
  });

  it.each(["Test", "Revoke"])("does not toast a retired %s after hiding and showing the retained tab", async action => {
    let finish!: (value: unknown) => void;
    const work = new Promise(resolve => { finish = resolve; });
    let revoked = false;
    const postJson = vi.fn().mockImplementationOnce(async () => {
      const result = await work; revoked = action === "Revoke"; return revoked ? paymentSecret({ status: "revoked" }) : result;
    }).mockResolvedValue({ succeeded: true, code: "resolved" });
    let holdList = false;
    let listCalls = 0;
    let finishList!: (items: unknown[]) => void;
    const resumedList = new Promise<unknown[]>(resolve => { finishList = resolve; });
    const { container, setVisible } = render({ postJson, getItems: () => ++listCalls && holdList
      ? resumedList : [paymentSecret({ status: revoked ? "revoked" : "active" })] });
    await waitForText(container, "Payments API");
    await clickSecretAction(container, "payments.api", action);
    await waitFor(() => postJson.mock.calls.length === 1);
    holdList = true;
    setVisible(false); setVisible(true);
    await waitFor(() => listCalls > 1);
    finish({ succeeded: true, code: "resolved" }); await work; await Promise.resolve();
    expect(notifications.notify).not.toHaveBeenCalled();
    finishList([paymentSecret({ status: action === "Revoke" ? "revoked" : "active" })]);
    await waitFor(() => container.querySelector('[data-secret-open="payments.api"]') !== null);
    if (action === "Revoke") await waitFor(() => container.querySelector(".studio-status-chip")?.textContent === "Revoked");
    await clickSecretAction(container, "payments.api", "Test");
    await waitFor(() => notifications.notify.mock.calls.length === 1);
    expect(postJson).toHaveBeenCalledTimes(2);
    expect(notifications.notify.mock.calls[0][0].title).toBe("Secret test succeeded.");
  });

  it.each(["success", "failure"] as const)("reconciles an owned revoke %s after the resumed list read precedes its result", async outcome => {
    let finish!: () => void; let revoked = false;
    const delayed = new Promise<void>(resolve => { finish = resolve; });
    const postJson = vi.fn(async () => { await delayed; if (outcome === "failure") throw new Error("Revoke refused."); revoked = true; return paymentSecret({ status: "revoked" }); });
    const { container, setVisible, listRequests } = render({ postJson, getItems: () => [paymentSecret({ status: revoked ? "revoked" : "active" })] });
    await waitForText(container, "Payments API"); await clickSecretAction(container, "payments.api", "Revoke");
    await waitFor(() => postJson.mock.calls.length === 1);
    const before = listRequests.length;
    setVisible(false); setVisible(true);
    await waitFor(() => listRequests.length > before && container.querySelector("tr td") !== null);
    expect(revoked).toBe(false);
    finish();
    if (outcome === "success") await waitFor(() => container.querySelector(".studio-status-chip")?.textContent === "Revoked");
    else await waitForText(container, "Revoke refused.");
    if (outcome === "success") expect(listRequests.length).toBeGreaterThan(before + 1);
    expect(notifications.notify).not.toHaveBeenCalled();
  });

  it.each([["Revoke", false], ["Revoke", true], ["Delete", false], ["Delete", true]] as const)("honors a confirmed %s after hiding its owning tab (returned=%s)", async (action, returnBeforeConfirm) => {
    let finish!: (confirmed: boolean) => void;
    const work = new Promise<boolean>(resolve => { finish = resolve; });
    const confirm = vi.fn(() => work);
    let accepted = false;
    const mutation = vi.fn(async () => { accepted = true; return paymentSecret({ status: "revoked" }); });
    const view = render({ confirm, postJson: mutation, deleteJson: mutation,
      getItems: () => action === "Delete" && accepted ? [] : [paymentSecret({ status: accepted ? "revoked" : "active" })] });
    await waitForText(view.container, "Payments API");
    await clickSecretAction(view.container, "payments.api", action);
    await waitFor(() => confirm.mock.calls.length === 1);
    view.setVisible(false);
    if (returnBeforeConfirm) view.setVisible(true);
    finish(true);
    await waitFor(() => mutation.mock.calls.length === 1);
    view.setVisible(true);
    await waitFor(() => action === "Delete"
      ? view.container.querySelector('[data-secret-open="payments.api"]') === null && view.container.textContent?.includes("No secrets yet") === true
      : view.container.querySelector(".studio-status-chip")?.textContent === "Revoked");
    expect(mutation).toHaveBeenCalledTimes(1);
    expect(notifications.notify).not.toHaveBeenCalled();
    view.unmount();
  });

  it("does not write after a cancelled confirmation", async () => {
    let finish!: (confirmed: boolean) => void;
    const work = new Promise<boolean>(resolve => { finish = resolve; });
    const confirm = vi.fn(() => work), postJson = vi.fn();
    const view = render({ postJson, confirm });
    await waitForText(view.container, "Payments API");
    await clickSecretAction(view.container, "payments.api", "Revoke");
    await waitFor(() => confirm.mock.calls.length === 1);
    finish(false); await work; await Promise.resolve();
    expect(postJson).not.toHaveBeenCalled();
    expect(notifications.notify).not.toHaveBeenCalled();
  });

  it.each(["Revoke", "Delete"] as const)("shows the result of %s when the refresh after it fails", async action => {
    let accepted = false;
    // Someone renamed the secret since the list was loaded.
    const accept = vi.fn(async () => { accepted = true; return paymentSecret({ status: "revoked", displayName: "Renamed API" }); });
    const { container } = render({ postJson: accept, deleteJson: accept, getItems: () => {
      if (accepted) throw new Error("temporary network failure");
      return [paymentSecret({ status: "active" }), secret({ id: "other", name: "other", displayName: "Other" })];
    } });
    await waitForText(container, "Payments API");
    await clickSecretAction(container, "payments.api", action);
    await waitForText(container, "Secrets could not be loaded");
    if (action === "Revoke") {
      expect(container.querySelector(".studio-status-chip")?.textContent).toBe("Revoked");
      expect(container.textContent).toContain("Renamed API");
    } else {
      expect(container.textContent).not.toContain("Payments API");
      expect(document.activeElement).toBe(container.querySelector("[role=group][tabindex='-1']"));
    }
  });

  it.each(["Revoke", "Delete"] as const)("does not show an answer from before %s while another filter loads", async action => {
    let accepted = false;
    let answerOldRead!: () => void;
    const accept = vi.fn(async () => { accepted = true; return paymentSecret({ status: "revoked" }); });
    const read = () => action === "Delete" && accepted ? [] : [paymentSecret({ status: accepted ? "revoked" : "active" })];
    const { container, listRequests } = render({ postJson: accept, deleteJson: accept, getItems: url => {
      const items = read();
      return url.includes("typeName") && !accepted ? new Promise(resolve => { answerOldRead = () => resolve(items); }) : items;
    } });
    await waitForText(container, "Payments API");
    selectValue(filter(container, "Type"), "text");
    await waitFor(() => listRequests.length === 2);
    await clickSecretAction(container, "payments.api", action);
    await waitFor(() => listRequests.length === 3);
    answerOldRead();
    await waitFor(() => action === "Delete" ? !container.textContent?.includes("Payments API") : container.querySelector(".studio-status-chip")?.textContent === "Revoked");
  });

  it("clears entered rotation material and visibility when the target secret changes", async () => {
    const { container } = render({ getItems: () => [paymentSecret(), secret({ id: "2", name: "other.api", displayName: "Other API" })] });
    await waitForText(container, "Other API");
    await clickSecretAction(container, "payments.api", "Rotate");
    change(container.querySelector<HTMLInputElement>('input[data-secret-field="value"]')!, "dummy-new-value");
    await waitFor(() => container.querySelector<HTMLInputElement>('input[data-secret-field="value"]')?.value === "dummy-new-value");
    flushSync(() => [...container.querySelectorAll<HTMLButtonElement>("button")].find(button =>
      button.getAttribute("title") === "Show value" || (button.textContent ?? "").includes("Show value"))!.click());
    expect(container.querySelector<HTMLInputElement>('input[data-secret-field="value"]')?.type).toBe("text");
    await clickSecretAction(container, "other.api", "Rotate");
    const input = container.querySelector<HTMLInputElement>('input[data-secret-field="value"]')!;
    expect(input.value).toBe("");
    expect(input.type).toBe("password");
  });

  it("offers creation from an empty collection without a blank details panel", async () => {
    const { container } = render({ getItems: () => [] });
    await waitForText(container, "No secrets yet");
    expect(container.querySelector(".secrets-detail")).toBeNull();
    expect(container.textContent).not.toContain("Select a secret.");
    clickButton(container, "New secret");
    await waitFor(() => !!container.querySelector(".secrets-create-shell[role=dialog]"));
  });

  it("retains the standalone create form across option failure and retries in place", async () => {
    let calls = 0;
    const descriptors = { types: [{ name: "text", displayName: "Text", supportedStoreNames: ["encrypted"] }], stores: [{ name: "encrypted", displayName: "Encrypted", isReadOnly: false }], scopes: [] };
    const { container } = render({ getDescriptors: () => { if (++calls === 3) throw new Error("private-options-error"); return descriptors; } });
    await waitForText(container, "Payments API"); clickButton(container, "New secret");
    await waitFor(() => container.querySelector(".secrets-create-form") !== null);
    const name = container.querySelector<HTMLInputElement>('[data-secret-field="name"]')!;
    const value = container.querySelector<HTMLInputElement>('[data-secret-field="value"]')!;
    change(name, "AuthoredSecret"); change(value, "material");
    const storage = [...container.querySelectorAll<HTMLButtonElement>("[role=tab]")].find(t => t.textContent?.startsWith("Storage & lifetime"))!;
    flushSync(() => storage.click()); clickButton(container, "Refresh scope suggestions");
    await waitForText(container, "Secret options could not be loaded.");
    expect(container.querySelector("table")).toBeNull(); expect(name.value).toBe("AuthoredSecret"); expect(value.value).toBe("material");
    clickButton(container, "Retry secret options"); await waitFor(() => calls === 4);
    await waitFor(() => !container.textContent?.includes("Secret options could not be loaded."));
    expect(name.value).toBe("AuthoredSecret"); expect(value.value).toBe("material");
  });

  it("loads the secret options again after they failed", async () => {
    let descriptorRequests = 0;
    let finishRetry!: (value: unknown) => void;
    const pendingRetry = new Promise(resolve => { finishRetry = resolve; });
    const { container } = render({ getDescriptors: () => {
      descriptorRequests++;
      if (descriptorRequests === 1) throw new Error("initial catalog failure");
      return pendingRetry;
    } });
    await waitFor(() => !!container.textContent?.includes("Secret options could not be refreshed."));

    clickButton(container, "Try again");
    await waitFor(() => descriptorRequests === 2);
    finishRetry({
      types: [{ name: "text", displayName: "Text", description: "", editorHint: "text", supportedStoreNames: ["encrypted"] }],
      stores: [{ name: "encrypted", displayName: "Encrypted", description: "", capabilities: 1, isReadOnly: false }]
    });
    await waitFor(() => !container.textContent?.includes("Secret options could not be refreshed."));
  });

  it("lets the server apply the filters to every secret and clears them together", async () => {
    const { container, listRequests } = render({ getItems: url => new URL(url, "https://fixture.example").searchParams.has("status") ? [] : [paymentSecret()] });
    await waitForText(container, "Payments API");
    selectValue(filter(container, "Type"), "text");
    selectValue(filter(container, "Status"), "revoked");
    await waitForText(container, "No secrets match your filters");
    expect(listRequests.at(-1)).toBe("/secrets?page=0&pageSize=100&typeName=text&status=revoked");
    clickButton(container, "Clear filters");
    await waitForText(container, "Payments API");
    expect(listRequests.at(-1)).toBe("/secrets?page=0&pageSize=100");
  });

  it("loads the next part of a long list and keeps it on a refresh", async () => {
    const last = secret({ id: "101", name: "last.secret", displayName: "Last secret" });
    // The last item of the first part moved to the second, as after another user's change.
    const { container, listRequests } = render({ totalCount: 101,
      getItems: url => url.includes("page=1") ? [inventoryPage()[99], last] : inventoryPage() });
    await waitForText(container, "100 of 101 secrets");
    clickButton(container, "Load more");
    await waitForText(container, "Last secret");
    expect(listRequests.at(-1)).toContain("page=1&");
    expect(container.querySelectorAll("tbody tr")).toHaveLength(101);
    expect([...container.querySelectorAll("button")].some(button => button.textContent === "Load more")).toBe(false);

    const before = listRequests.length;
    container.querySelector<HTMLButtonElement>("button[aria-label='Refresh secrets']")!.click();
    await waitFor(() => listRequests.length === before + 2 && container.querySelector<HTMLButtonElement>("button[aria-label='Refresh secrets']")?.disabled === false);
    expect(container.querySelectorAll("tbody tr")).toHaveLength(101);
  });

  it("counts a deleted secret once when two parts of the list hold it", async () => {
    let deleted = false;
    const moved = inventoryPage()[99] as { name: string };
    const { container } = render({ totalCount: 101, deleteJson: vi.fn(async () => { deleted = true; }), getItems: url => {
      if (deleted) throw new Error("temporary network failure");
      return url.includes("page=1") ? [moved, secret({ id: "101", name: "last.secret", displayName: "Last secret" })] : inventoryPage();
    } });
    await waitForText(container, "100 of 101 secrets");
    clickButton(container, "Load more");
    await waitForText(container, "Last secret");
    await clickSecretAction(container, moved.name, "Delete");
    await waitForText(container, "100 secrets");
  });

  it("still offers the rest of a long list after a delete whose refresh fails", async () => {
    let deleted = false;
    const { container } = render({ totalCount: 201, deleteJson: vi.fn(async () => { deleted = true; }), getItems: () => {
      if (deleted) throw new Error("temporary network failure");
      return inventoryPage();
    } });
    await waitForText(container, "100 of 201 secrets");
    await clickSecretAction(container, (inventoryPage()[0] as { name: string }).name, "Delete");
    await waitForText(container, "99 of 200 secrets");
    expect([...container.querySelectorAll("button")].some(button => button.textContent === "Load more")).toBe(true);
  });

  it("offers the scopes of the kept list when its refresh fails", async () => {
    let lists = 0;
    const { container } = render({ getItems: () => {
      if (++lists > 1) throw new Error("temporary network failure");
      return [paymentSecret({ scope: "scope.A" })];
    } });
    await waitForText(container, "Payments API");
    clickButton(container, "New secret");
    await waitFor(() => container.querySelector(".secrets-create-form") !== null);
    clickButton(container, "Cancel");
    await waitForText(container, "Secrets could not be loaded");
    expect([...filter(container, "Scope").options].map(option => option.value)).toEqual(["", "scope.A"]);
  });

  it("offers the scopes seen so far and keeps the selected one", async () => {
    const all = [paymentSecret({ scope: "scope.A" }), secret({ id: "2", name: "smtp", displayName: "SMTP", scope: "scope.B" })];
    const { container } = render({ getItems: url => {
      const scope = new URL(url, "https://fixture.example").searchParams.get("scope");
      return getSearchTerm(url) ? [] : all.filter(item => !scope || item.scope === scope);
    } });
    await waitForText(container, "SMTP");
    selectValue(filter(container, "Scope"), "scope.A");
    await waitFor(() => !container.textContent?.includes("SMTP"));
    expect([...filter(container, "Scope").options].map(option => option.value)).toEqual(["", "scope.A", "scope.B"]);
    change(container.querySelector<HTMLInputElement>("input[aria-label='Search secrets']")!, "missing");
    await waitForText(container, "No secrets match your filters");
    expect(filter(container, "Scope").value).toBe("scope.A");
  });

  it("reloads the most recently typed search after saving metadata", async () => {
    let current = paymentSecret({ scope: "scope.A" });
    const putJson = vi.fn(async (_url: string, request: { displayName: string; description: string }) => {
      current = paymentSecret({ ...request, scope: "scope.A" });
      return current;
    });
    const { container, listRequests } = render({
      getItems: () => [current],
      getTotalCount: () => 1,
      putJson
    });
    await waitForText(container, "Payments API");

    const search = container.querySelector<HTMLInputElement>("input[aria-label='Search secrets']")!;
        change(search, "draftB");
    await waitFor(() => getSearchTerm(listRequests.at(-1)!) === "draftB");
    await openEditor(container);
    flushSync(() => change(container.querySelector<HTMLInputElement>(".studio-detail-page form input")!, "Updated payments"));
    clickButton(container, "Save");
    await waitFor(() => notifications.notify.mock.calls.some(([input]) => input.title === "Secret saved."));
    await returnToList(container);
    await waitFor(() => container.querySelector("table") !== null);

    expect(putJson).toHaveBeenCalledWith("/secrets/payments.api", { displayName: "Updated payments", description: "Token for payment provider" });
    expect(getSearchTerm(listRequests.at(-1)!)).toBe("draftB");
    expect(container.querySelector<HTMLInputElement>("input[aria-label='Search secrets']")?.value).toBe("draftB");
  });

  it("shows no results of another search when a search fails, and retries that search", async () => {
    let fail = true;
    const { container, listRequests } = render({ getItems: url => {
      if (getSearchTerm(url) !== "smtp") return [paymentSecret()];
      if (fail) throw new Error("private-backend-detail");
      return [secret({ id: "2", name: "smtp", displayName: "SMTP" })];
    } });
    await waitForText(container, "Payments API");
    change(container.querySelector<HTMLInputElement>("input[aria-label='Search secrets']")!, "smtp");
    await waitForText(container, "Secrets could not be loaded");
    expect(container.textContent).not.toContain("Payments API");
    expect(container.textContent).not.toContain("private-backend-detail");
    fail = false;
    clickButton(container, "Try again");
    await waitForText(container, "SMTP");
    expect(getSearchTerm(listRequests.at(-1)!)).toBe("smtp");
  });

  it("removes the secrets when the user may no longer see them", async () => {
    let denied = false;
    const { container } = render({ getItems: () => {
      if (denied) throw new StudioHttpError(403, "Forbidden");
      return [paymentSecret({ scope: "scope.A" })];
    } });
    await waitForText(container, "Payments API");
    denied = true;
    selectValue(filter(container, "Status"), "active");
    await waitForText(container, "You don't have permission to view this list.");
    expect(container.textContent).not.toContain("Payments API");
    expect([...filter(container, "Scope").options].map(option => option.value)).toEqual([""]);
  });

  it("keeps an empty search distinct from an empty collection", async () => {
    const { container } = render({ getItems: () => [] });
    await waitForText(container, "No secrets yet");
    change(container.querySelector<HTMLInputElement>("input[aria-label='Search secrets']")!, "missing-secret");
    await waitForText(container, "No secrets match your search");
    expect(container.textContent).not.toContain("No secrets yet");
    clickButton(container, "Clear search");
    await waitForText(container, "No secrets yet");
  });

  it("does not let a slower earlier search replace the latest result", async () => {
    let finishEarlier!: () => void;
    let earlierFinished!: () => void;
    const earlierResponseFinished = new Promise<void>(resolve => { earlierFinished = resolve; });
    const { container, listRequests } = render({
      getItems: url => {
        const term = getSearchTerm(url);
        if (term === "earlier") {
          return new Promise(resolve => {
            finishEarlier = () => {
              resolve([secret({ id: "2", name: "earlier.secret", displayName: "Earlier result" })]);
              earlierFinished();
            };
          });
        }
        return term === "latest"
          ? [secret({ id: "3", name: "latest.secret", displayName: "Latest result" })]
          : [paymentSecret()];
      },
      getTotalCount: (_items, url) => getSearchTerm(url) === "earlier" ? 2 : 1
    });
    await waitForText(container, "Payments API");
    const search = container.querySelector<HTMLInputElement>("input[aria-label='Search secrets']")!;

    change(search, "earlier");
    await waitFor(() => !!finishEarlier);
    expect(new URL(listRequests.at(-1)!, "https://fixture.example").searchParams.get("search")).toBe("earlier");

    change(search, "latest");
    await waitForText(container, "Latest result");
    finishEarlier();
    await earlierResponseFinished;
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(container.querySelector("[data-secret-open='latest.secret']")).not.toBeNull();
    expect(container.querySelector("[data-secret-open='earlier.secret']")).toBeNull();
    expect(container.querySelector("footer")?.textContent).toBe("1 secret");
  });

  it("does not turn descriptor scope suggestions into inventory filters", async () => {
    const { container } = render({
      getItems: () => [],
      getDescriptors: () => ({
        types: [],
        stores: [],
        scopes: [{ name: "advisory.scope", displayName: "Advisory scope", description: "Suggestion only.", source: "Fixture" }]
      })
    });
    await waitForText(container, "No secrets yet");
    const scope = filter(container, "Scope");

    expect([...scope.options].map(option => option.value)).toEqual([""]);
  });

  it("finds a known later record by name and display name through Search and Enter", async () => {
    const laterSecret = secret({
      id: "beyond-first-page",
      name: "known.later.secret",
      displayName: "Known later credentials",
      scope: "Integration:Later"
    });
    const firstPage = inventoryPage();
    const getSecret = vi.fn((name: string) => { expect(name).toBe(laterSecret.name); return laterSecret; });
    const { container, listRequests, metadataRequests } = render({
      getSecret,
      getItems: url => {
        const term = getSearchTerm(url);
        return term === laterSecret.name || term === laterSecret.displayName ? [laterSecret] : firstPage;
      },
      getTotalCount: (_items, url) => getSearchTerm(url) ? 1 : 101
    });
    await waitForText(container, "Inventory secret 1");
    expect(container.querySelector("[data-secret-open='known.later.secret']")).toBeNull();
    const search = container.querySelector<HTMLInputElement>("input[aria-label='Search secrets']")!;

    change(search, laterSecret.name);
    await waitForText(container, "Known later credentials");
    expect(container.querySelector("[data-secret-open='known.later.secret']")).not.toBeNull();
    expect(getSearchTerm(listRequests.at(-1)!)).toBe(laterSecret.name);
    expect(new URL(listRequests.at(-1)!, "https://fixture.example").searchParams.get("pageSize")).toBe("100");

    selectValue(filter(container, "Scope"), laterSecret.scope!);
    const trigger = container.querySelector<HTMLButtonElement>("[data-secret-open='known.later.secret']")!;
    trigger.focus();
    flushSync(() => trigger.click());
    expect(container.querySelector(".studio-detail-page")).not.toBeNull();
    await waitFor(() => metadataRequests.length === 1);
    expect(metadataRequests).toEqual([`/secrets/${encodeURIComponent(laterSecret.name)}`]);
    expect(getSecret).toHaveBeenCalledWith(laterSecret.name);
    await waitFor(() => container.querySelector(".studio-detail-page form") !== null);
    await returnToList(container);
    await waitFor(() => !container.querySelector(".studio-detail-page"));
    await waitFor(() => document.activeElement?.getAttribute("data-secret-open") === "known.later.secret");
    expect(container.querySelector("[data-secret-open='known.later.secret']")).not.toBeNull();
    expect(filter(container, "Scope").value).toBe(laterSecret.scope);

    const returnedSearch = container.querySelector<HTMLInputElement>('input[aria-label="Search secrets"]')!;
    change(returnedSearch, laterSecret.displayName);
    await waitFor(() => getSearchTerm(listRequests.at(-1)!) === laterSecret.displayName);
    expect(getSearchTerm(listRequests.at(-1)!)).toBe(laterSecret.displayName);
    expect(container.querySelector("[data-secret-open='known.later.secret']")).not.toBeNull();
    expect(container.textContent).not.toContain("raw-secret-value");
  });

  it("keeps unavailable results distinct from an empty collection and retries", async () => {
    let fail = true;
    const { container } = render({ getItems: () => {
      if (fail) throw new Error("private-backend-detail");
      return [];
    } });
    await waitForText(container, "Secrets could not be loaded");
    expect(container.querySelector("[role=alert]")).not.toBeNull();
    expect(container.textContent).not.toContain("No secrets yet");
    expect(container.textContent).not.toContain("private-backend-detail");
    fail = false;
    clickButton(container, "Try again");
    await waitForText(container, "No secrets yet");
  });

  it("renders metadata without raw secret values", async () => {
    const { container, unmount } = render();

    await waitForText(container, "Payments API");

    expect(container.textContent).toContain("payments.api");
    expect(container.querySelector("a[data-secret-open='payments.api']")).not.toBeNull();
    expect(container.textContent).not.toContain("raw-secret-value");
    unmount();
  });

  it("copies only the technical name from both the list and details", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText } });
    const { container } = render();
    await waitForText(container, "Payments API");
    const listCopy = container.querySelector<HTMLButtonElement>('button[aria-label="Copy technical name payments.api"]')!;
    flushSync(() => listCopy.click());
    await waitFor(() => writeText.mock.calls.length === 1);
    await openEditor(container);
    const buttons = [...container.querySelectorAll<HTMLButtonElement>("button[aria-label='Copy technical name payments.api']")];
    expect(buttons).toHaveLength(1);
    for (const button of buttons) {
      button.dispatchEvent(new MouseEvent("click", { bubbles: true }));
      await waitFor(() => notifications.notify.mock.calls.some(([input]) => input.title === "Secret name copied."));
      expect(button.parentElement?.textContent).not.toContain("Copied");
    }
    expect(writeText.mock.calls).toEqual([["payments.api"], ["payments.api"]]);
    expect(JSON.stringify(writeText.mock.calls)).not.toContain("raw-secret-value");
  });

  it("reports clipboard failure without claiming a name was copied", async () => {
    Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText: vi.fn().mockRejectedValue(new Error("denied")) } });
    const { container } = render();
    await waitForText(container, "Payments API");
    container.querySelector<HTMLButtonElement>("button[aria-label='Copy technical name payments.api']")!.click();
    await waitForText(container, "Could not copy technical name");
    expect(container.textContent).not.toContain("Copied");
    expect(container.textContent).toContain("payments.api");
  });

  it("returns to the list containing the created secret after refresh", async () => {
    let created = false;
    const postJson = vi.fn(async () => {
      created = true;
      return secret({ id: "2", name: "smtp-password", displayName: "SMTP Password" });
    });
    const { container, unmount } = render({
      getItems: () => created
        ? [paymentSecret(), secret({ id: "2", name: "smtp-password", displayName: "SMTP Password" })]
        : [paymentSecret()],
      postJson
    });

    await waitForText(container, "Payments API");
    clickButton(container, "New secret");
    await waitFor(() => !!container.querySelector(".secrets-create-form"));
    const inputs = Array.from(container.querySelectorAll<HTMLInputElement>(".secrets-create-form input"));
    change(inputs[0], "smtp-password");
    change([...container.querySelectorAll<HTMLInputElement>(".secrets-create-form input")].find(i => i.labels?.[0]?.textContent?.trim() === "Display name")!, "SMTP Password");
    change(container.querySelector<HTMLInputElement>('input[data-secret-field="value"]')!, "secret-value");
    clickButton(container, "Create", ".secrets-create-form");

    await waitFor(() => notifications.notify.mock.calls.some(([input]) => input.title === "Secret created."));
    expect(container.querySelector(".studio-detail-page")).toBeNull();
    expect(container.querySelector(".secrets-detail")).toBeNull();
    await waitForText(container, "smtp-password");
    expect(postJson).toHaveBeenCalledWith("/secrets", expect.objectContaining({ value: "secret-value" }));
    expect(notifications.notify).toHaveBeenCalledTimes(1);
    expect(container.querySelector('[role="alert"]')).toBeNull();
    unmount();
  });

  it("sends an empty description when metadata description is cleared", async () => {
    const putJson = vi.fn(async () => paymentSecret({ description: "" }));
    const { container, unmount } = render({ putJson });

    await waitForText(container, "Payments API");
    await openEditor(container);
    await waitFor(() => container.querySelector<HTMLInputElement>(".studio-detail-page form input")?.value === "Payments API");
    change(container.querySelector<HTMLTextAreaElement>(".studio-detail-page form textarea")!, "");
    clickButton(container, "Save");

    await waitFor(() => putJson.mock.calls.length > 0);
    expect(putJson).toHaveBeenCalledWith("/secrets/payments.api", { displayName: "Payments API", description: "" });
    unmount();
  });
});

function render(options: {
  getItems?(url: string): unknown[] | Promise<unknown[]>;
  getSecret?(name: string): unknown | Promise<unknown>;
  totalCount?: number;
  getTotalCount?(items: unknown[], url: string): number;
  getDescriptors?(): unknown | Promise<unknown>;
  postJson?: ReturnType<typeof vi.fn>;
  putJson?: ReturnType<typeof vi.fn>;
  deleteJson?: ReturnType<typeof vi.fn>;
  confirm?: ReturnType<typeof vi.fn>;
} = {}) {
  const host = document.createElement("div");
  document.body.appendChild(host);
  const root = createRoot(host);
  const listRequests: string[] = [];
  const metadataRequests: string[] = [];
  const dialogs = {
    confirm: options.confirm ?? vi.fn(async () => true),
    prompt: vi.fn(async () => null),
    alert: vi.fn(async () => {})
  };
  const metadataByName = new Map<string, unknown>();
  const context: StudioEndpointContext = {
    baseUrl: "",
    http: {
      requestJson: vi.fn(),
      getJson: async <T,>(url: string): Promise<T> => {
        if (url.includes("descriptors")) {
          if (options.getDescriptors) return await options.getDescriptors() as T;
          return {
            types: [{ name: "text", displayName: "Text", description: "", editorHint: "text", supportedStoreNames: ["encrypted"] }],
            stores: [{ name: "encrypted", displayName: "Encrypted", description: "", capabilities: 1, isReadOnly: false }]
          } as T;
        }
        if (url.startsWith("/secrets/")) {
          metadataRequests.push(url);
          const name = decodeURIComponent(url.split("/").at(-1)!);
          const record = options.getSecret ? await options.getSecret(name) : metadataByName.get(name.toLowerCase());
          if (!record) throw Object.assign(new Error("Secret not found."), { status: 404 });
          return record as T;
        }
        listRequests.push(url);
        const items = await options.getItems?.(url) ?? [paymentSecret()];
        for (const item of items) {
          if (typeof item === "object" && item !== null && "name" in item) metadataByName.set(String(item.name).toLowerCase(), item);
        }
        return {
          items,
          totalCount: options.getTotalCount?.(items, url) ?? options.totalCount ?? items.length,
          rawValue: "raw-secret-value"
        } as T;
      },
      postJson: async <T,>(url: string, request: unknown) => {
        const response = await (options.postJson ?? vi.fn())(url, request);
        if (response !== undefined || url !== "/secrets") return response as T;
        const created = request as { name: string; displayName: string };
        return secret({ id: created.name, name: created.name, displayName: created.displayName }) as T;
      },
      putJson: options.putJson ?? vi.fn(),
      deleteJson: options.deleteJson ?? vi.fn(),
      postForm: vi.fn()
    }
  };
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  let visible = true;
  let secondList = false;
  function Harness() {
    const [path, setPath] = useState("/security/secrets");
    const navigate = (next: string) => settleStudioNavigationReview(reviewStudioNavigation(path, next), allowed => {
      if (!allowed) return;
      window.history.pushState(window.history.state, "", next);
      setPath(next);
    });
    const pathname = new URL(path, window.location.origin).pathname;
    const api = { backend: context, dialogs, notifications } as unknown as ElsaStudioModuleApi;
    if (pathname.endsWith("/new")) return <SecretEditorPage api={api} navigate={navigate} />;
    if (pathname.endsWith("/edit")) return <SecretEditorPage api={api} name={decodeURIComponent(pathname.split("/").at(-2)!)} navigate={navigate} />;
    return <SecretsPage context={context} dialogs={dialogs} navigate={navigate} notifications={notifications} />;
  }
  const renderPage = () => flushSync(() => root.render(
    <QueryClientProvider client={client}><React.Activity mode={visible ? "visible" : "hidden"}><Harness /></React.Activity>{secondList ? <SecretsPage context={context} dialogs={dialogs} navigate={() => {}} notifications={notifications} /> : null}</QueryClientProvider>
  ));
  renderPage();

  const unmount = () => {
    flushSync(() => root.unmount());
    host.remove();
    cleanup.delete(unmount);
  };
  cleanup.add(unmount);
  return { container: document.body, unmount, listRequests, metadataRequests, setVisible: (next: boolean) => { visible = next; renderPage(); }, openSecondList: () => { secondList = true; renderPage(); } };
}

function filter(container: HTMLElement, label: string) {
  return [...container.querySelectorAll<HTMLSelectElement>("[role=search] select")].find(select => select.labels?.[0]?.textContent === label)!;
}

function getSearchTerm(url: string) {
  return new URL(url, "https://fixture.example").searchParams.get("search") ?? "";
}

function inventoryPage(displayPrefix = "Inventory") {
  return Array.from({ length: 100 }, (_, index) => secret({
    id: String(index + 1),
    name: `${displayPrefix.toLowerCase()}.secret.${index + 1}`,
    displayName: `${displayPrefix} secret ${index + 1}`,
    scope: `scope.${index + 1}`
  }));
}

function paymentSecret(overrides: Partial<ReturnType<typeof secret>> = {}) {
  return secret({
    id: "1",
    name: "payments.api",
    displayName: "Payments API",
    description: "Token for payment provider",
    ...overrides
  });
}

function secret(overrides: {
  id: string;
  name: string;
  displayName: string;
  description?: string;
  scope?: string;
  tags?: string[];
  currentVersion?: number | null;
  createdAt?: string;
  updatedAt?: string | null;
  expiresAt?: string | null;
  status?: string;
}) {
  return {
    id: overrides.id,
    name: overrides.name,
    displayName: overrides.displayName,
    typeName: "text",
    storeName: "encrypted",
    tags: overrides.tags ?? [],
    status: overrides.status ?? "active",
    currentVersion: overrides.currentVersion ?? 1,
    createdAt: overrides.createdAt ?? "2026-06-24T00:00:00Z",
    updatedAt: overrides.updatedAt,
    expiresAt: overrides.expiresAt,
    description: overrides.description ?? "",
    scope: overrides.scope
  };
}

function change(element: HTMLInputElement | HTMLTextAreaElement, value: string) {
  const prototype = element instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  const descriptor = Object.getOwnPropertyDescriptor(prototype, "value");
  descriptor?.set?.call(element, value);
  element.dispatchEvent(new Event("input", { bubbles: true }));
}

function clickButton(container: HTMLElement, text: string, selector = "") {
  const root = selector ? container.querySelector(selector)! : container;
  const button = Array.from(root.querySelectorAll("button")).find(item => item.textContent?.trim() === text);
  if (!button) throw new Error(`Button not found: ${text}`);
  button.dispatchEvent(new MouseEvent("click", { bubbles: true }));
}

async function waitForText(container: HTMLElement, text: string) {
  await waitFor(() => container.textContent?.includes(text) ?? false);
}

async function waitFor(predicate: () => boolean) {
  for (let i = 0; i < 20; i++) {
    if (predicate()) return;
    await new Promise(resolve => setTimeout(resolve, 0));
  }
  throw new Error("Timed out waiting for predicate.");
}

function selectValue(element: HTMLSelectElement, value: string) {
  flushSync(() => {
    Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, "value")?.set?.call(element, value);
    element.dispatchEvent(new Event("change", { bubbles: true }));
  });
}

async function openEditor(container: HTMLElement) {
  const trigger = container.querySelector<HTMLButtonElement>("a[data-secret-open='payments.api']")!;
  trigger.focus();
  flushSync(() => trigger.click());
  await waitFor(() => container.querySelector(".studio-detail-page form") !== null);
  return trigger;
}

async function returnToList(container: HTMLElement) {
  await waitFor(() => [...container.querySelectorAll<HTMLButtonElement>("nav button")].some(button => button.textContent === "Secrets" && !button.disabled));
  clickButton(container, "Secrets");
}

async function clickSecretAction(container: HTMLElement, secretName: string, action: string) {
  const menu = await openSecretMenu(container, secretName);
  await waitFor(() => !menuItem(menu, action).disabled);
  const item = menuItem(menu, action);
  flushSync(() => item.click());
  await waitFor(() => document.body.querySelector("[role='menu']") === null);
}

async function openSecretMenu(container: HTMLElement, secretName: string) {
  const trigger = container.querySelector<HTMLButtonElement>(`button[aria-label='Actions for ${secretName}']`);
  if (!trigger) throw new Error(`Secret action menu not found: ${secretName}`);
  trigger.getBoundingClientRect = () => ({ left: 20, right: 52, top: 20, bottom: 52, width: 32, height: 32 } as DOMRect);
  flushSync(() => trigger.click());
  await waitFor(() => document.body.querySelector("[role='menu']") !== null);
  return document.body.querySelector<HTMLElement>("[role='menu']")!;
}

function menuItem(menu: HTMLElement, action: string) {
  const item = [...menu.querySelectorAll<HTMLButtonElement>("[role='menuitem']")].find(button => button.textContent?.trim() === action);
  if (!item) throw new Error(`Secret action not found: ${action}`);
  return item;
}
