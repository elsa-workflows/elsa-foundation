import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioDetailPage, StudioPageSection, StudioSectionTable, type StudioDetailPageProps } from "../DetailPage";

let unmount: (() => void) | null = null;
afterEach(() => { unmount?.(); unmount = null; });

function render(initial: Partial<StudioDetailPageProps>) {
  const host = document.body.appendChild(document.createElement("div"));
  const root = createRoot(host);
  unmount = () => { flushSync(() => root.unmount()); host.remove(); };
  const update = (props: Partial<StudioDetailPageProps>) => flushSync(() => root.render(<StudioDetailPage title="SMTP" subject="secret" {...props} />));
  update(initial);
  return { host, update };
}
const button = (host: HTMLElement, name: string) => [...host.querySelectorAll("button")].find(button => button.textContent === name)!;
const section = <StudioPageSection title="Details"><input aria-label="Name" /></StudioPageSection>;

describe("StudioDetailPage", () => {
  it("takes the focus that the page before it lost, but not from a control in use", () => {
    const { host } = render({ children: section });
    expect(document.activeElement).toBe(host.querySelector("section"));
    unmount!();
    const control = document.body.appendChild(document.createElement("button"));
    control.focus();
    render({ children: section });
    expect(document.activeElement).toBe(control);
    control.remove();
  });

  it("shows a failed first load once, with a way to try again", () => {
    const onRefresh = vi.fn();
    const { host } = render({ error: "The server is not reachable.", onRefresh });
    expect(host.querySelectorAll("[role=alert]")).toHaveLength(1);
    expect(host.querySelector("[role=alert]")!.textContent).toContain("The secret could not be loaded");
    button(host, "Try again").click();
    expect(onRefresh).toHaveBeenCalledOnce();
  });

  it("keeps the focus on Refresh when the refresh brings another title", () => {
    const { host, update } = render({ onRefresh() {}, children: section });
    const refresh = host.querySelector<HTMLButtonElement>("button[aria-label='Refresh secret']")!;
    refresh.focus();
    update({ title: "Renamed", onRefresh() {}, children: section });
    expect(document.activeElement).toBe(refresh);
  });

  it("keeps the focus on the page when the entry that had it is deleted", () => {
    const table = (names: string[]) => <StudioPageSection title="Feeds"><StudioSectionTable title="Feeds" items={names} getKey={name => name}
      columns={[{ id: "name", header: "Name", render: name => name }]} rowActions={{ getLabel: name => name, getItems: () => [{ id: "delete", label: "Delete", onSelect() {} }] }} /></StudioPageSection>;
    const { host, update } = render({ children: table(["One", "Two"]) });
    host.querySelector<HTMLButtonElement>("button[aria-label='Actions for Two']")!.focus();
    update({ children: table(["One"]) });
    expect(document.activeElement?.className).toBe("studio-detail-sections");
  });

  it.each([
    ["moves to", "button", "The test failed."],
    ["leaves the focus in a field for", "input", ""]
  ])("%s a notice that appears out of view", (_, focused, expected) => {
    let top = -100;
    HTMLElement.prototype.scrollIntoView = () => { top = 0; };
    vi.spyOn(HTMLElement.prototype, "getBoundingClientRect").mockImplementation(() => ({ top }) as DOMRect);
    const content = <><button>Test</button><input /></>;
    const { host, update } = render({ children: content });
    host.querySelector<HTMLElement>(focused)!.focus();
    update({ children: content, notice: "The test failed." });
    expect(document.activeElement?.textContent).toBe(expected);
    vi.restoreAllMocks();
  });

  it("keeps the content when a refresh fails", () => {
    const { host } = render({ error: "The server is not reachable.", onRefresh() {}, children: section });
    expect(host.querySelector("input")).not.toBeNull();
    expect(host.querySelector("[role=alert]")!.textContent).toContain("The server is not reachable.");
  });

  it("saves and discards only when something changed", () => {
    const save = { dirty: false, saving: false, onSave: vi.fn(), onDiscard: vi.fn() };
    const { host, update } = render({ save, children: section });
    button(host, "Save").click();
    button(host, "Discard").click();
    expect(save.onSave).not.toHaveBeenCalled();
    expect(save.onDiscard).not.toHaveBeenCalled();
    update({ save: { ...save, dirty: true }, children: section });
    expect(host.textContent).toContain("You have unsaved changes.");
    button(host, "Save").click();
    button(host, "Discard").click();
    expect(save.onSave).toHaveBeenCalledOnce();
    expect(save.onDiscard).toHaveBeenCalledOnce();
  });

  it("saves only after a refresh, whose older values would replace the saved ones", () => {
    const save = { dirty: true, saving: false, onSave: vi.fn(), onDiscard() {} };
    const { host, update } = render({ save, loading: true, children: section });
    button(host, "Save").click();
    expect(save.onSave).not.toHaveBeenCalled();
    update({ save, loading: false, children: section });
    button(host, "Save").click();
    expect(save.onSave).toHaveBeenCalledOnce();
  });

  it("does not load again over unsaved changes or during a save", () => {
    const onRefresh = vi.fn();
    const save = { dirty: true, saving: false, onSave() {}, onDiscard() {} };
    const page = { error: "The server is not reachable.", onRefresh, children: section };
    const { host, update } = render({ ...page, save });
    const reload = () => { button(host, "Try again").click(); host.querySelector<HTMLButtonElement>("button[aria-label='Refresh secret']")!.click(); };
    reload();
    update({ ...page, save: { ...save, dirty: false, saving: true } });
    reload();
    expect(onRefresh).not.toHaveBeenCalled();
  });

  it("puts the focus back into the field that started the save", () => {
    const save = { dirty: true, saving: false, onSave() {}, onDiscard() {} };
    const { host, update } = render({ save, children: section });
    const input = host.querySelector("input")!;
    input.focus();
    host.querySelector("form")!.requestSubmit();
    update({ save: { ...save, saving: true }, children: section });
    input.blur();
    update({ save: { ...save, dirty: false }, children: section });
    expect(document.activeElement).toBe(input);
  });

  it("moves the focus to the first field that kept the save from going through", async () => {
    const { host } = render({ save: { dirty: true, saving: false, error: "Enter a name.", onSave() {}, onDiscard() {} }, children: <StudioPageSection title="Details"><input /><input aria-invalid /></StudioPageSection> });
    host.querySelector("form")!.requestSubmit();
    await vi.waitFor(() => expect(document.activeElement).toBe(host.querySelectorAll("input")[1]));
  });

  it("keeps the focus among the sections when an action removes its own button", () => {
    const { host, update } = render({ children: <StudioPageSection title="Response"><button>Approve</button></StudioPageSection> });
    button(host, "Approve").focus();
    update({ children: <StudioPageSection title="Response">Approved</StudioPageSection> });
    expect(document.activeElement).toBe(host.querySelector(".studio-detail-sections"));
  });

  it("renders views below the page header and styles SaveForm with StudioStickyActionBar", () => {
    const { host } = render({
      views: <div role="tablist" aria-label="Host"><button type="button" role="tab" aria-selected="true">Studio</button></div>,
      save: { dirty: true, saving: false, onSave() {}, onDiscard() {} },
      children: section
    });
    const header = host.querySelector(".studio-page-header")!;
    const views = host.querySelector(".studio-collection-views")!;
    expect(header.compareDocumentPosition(views) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(host.querySelector("footer.studio-save-bar.studio-sticky-action-bar")).not.toBeNull();
  });
});
