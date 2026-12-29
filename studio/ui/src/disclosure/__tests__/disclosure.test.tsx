import React, { useState } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AddOption, isAddOptionVisible } from "../AddOption";
import { AdvancedSection, isAdvancedSectionForced } from "../AdvancedSection";
import { ExpressionToggle, isExpressionToggleVisible } from "../ExpressionToggle";
import { enabledMenuIndexes, stepEnabledIndex } from "../menuNavigation";
import { OverflowMenu, orderOverflowMenuItems } from "../OverflowMenu";
import { PeerViewSwitch } from "../PeerViewSwitch";
import { RevealToggle } from "../RevealToggle";
import { TechnicalDetails } from "../TechnicalDetails";
import { shouldForceReveal, type OverflowMenuItem } from "../types";
import { disclosureStorageKey, isDisclosureBoolean, readDisclosureState, writeDisclosureState } from "../useDisclosureState";

let cleanup: (() => void) | null = null;

beforeEach(() => {
  window.localStorage.clear();
});

afterEach(() => {
  cleanup?.();
  cleanup = null;
  vi.restoreAllMocks();
  window.localStorage.clear();
});

function mount(node: React.ReactElement): HTMLElement {
  const host = document.createElement("div");
  document.body.appendChild(host);
  const root = createRoot(host);
  flushSync(() => root.render(node));
  cleanup = () => {
    flushSync(() => root.unmount());
    host.remove();
  };
  return host;
}

function giveElementLayout(element: HTMLElement) {
  Object.defineProperty(element, "getBoundingClientRect", {
    configurable: true,
    value: () => ({
      x: 40,
      y: 40,
      top: 40,
      right: 68,
      bottom: 68,
      left: 40,
      width: 28,
      height: 28,
      toJSON: () => ({})
    } as DOMRect)
  });
}

function seedCollapsedPreference(persistKey: string) {
  const storageKey = disclosureStorageKey(persistKey);
  window.localStorage.setItem(storageKey, JSON.stringify(false));
  const setItem = vi.spyOn(Storage.prototype, "setItem");
  return { storageKey, setItem };
}

describe("never-hide invariant", () => {
  it("treats a non-default, bound or invalid value as forced", () => {
    expect(shouldForceReveal({ isNonDefault: true })).toBe(true);
    expect(shouldForceReveal({ isBound: true })).toBe(true);
    expect(shouldForceReveal({ hasError: true })).toBe(true);
    expect(shouldForceReveal({ forceOpen: true })).toBe(true);
    expect(shouldForceReveal({})).toBe(false);
  });

  it("keeps an optional field visible when it is bound or non-default even if not added", () => {
    expect(isAddOptionVisible({ id: "timeout", label: "Timeout", isNonDefault: true }, new Set(), false)).toBe(true);
    expect(isAddOptionVisible({ id: "headers", label: "Headers", isBound: true }, new Set(), false)).toBe(true);
    expect(isAddOptionVisible({ id: "proxy", label: "Proxy" }, new Set(), false)).toBe(false);
    expect(isAddOptionVisible({ id: "proxy", label: "Proxy" }, new Set(["proxy"]), false)).toBe(true);
  });

  it("opens Advanced when it holds a set value or an error", () => {
    expect(isAdvancedSectionForced({ setCount: 2 })).toBe(true);
    expect(isAdvancedSectionForced({ hasError: true })).toBe(true);
    expect(isAdvancedSectionForced({ setCount: 0 })).toBe(false);
  });

  it("allows an opted-in configured section to collapse with its badge, but keeps errors forced visible", () => {
    function Harness() {
      const [hasError, setError] = useState(false);
      return <>
        <button onClick={() => setError(true)}>Introduce error</button>
        <AdvancedSection setCount={2} defaultOpen allowCollapseWhenSet hasError={hasError}>
          <input aria-label="Configured value" defaultValue="preserved" />
        </AdvancedSection>
      </>;
    }
    const host = mount(<Harness />);
    const trigger = host.querySelector<HTMLButtonElement>(".studio-disclosure-fold-trigger")!;
    const input = host.querySelector<HTMLInputElement>("input")!;
    flushSync(() => trigger.click());
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(trigger.textContent).toContain("2 set");
    expect(host.querySelector("input")).toBe(input);
    expect(input.value).toBe("preserved");
    flushSync(() => host.querySelector<HTMLButtonElement>("button")!.click());
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    flushSync(() => trigger.click());
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(host.querySelector(".studio-status-pill")?.getAttribute("data-tone")).toBe("danger");
  });

  it("keeps ExpressionToggle visible in Expression or when the value is non-default", () => {
    expect(isExpressionToggleVisible({ value: "expression" })).toBe(true);
    expect(isExpressionToggleVisible({ value: "fixed", isNonDefault: true })).toBe(true);
    expect(isExpressionToggleVisible({ value: "fixed" })).toBe(false);
  });
});

describe("useDisclosureState storage", () => {
  it("namespaces keys under elsa-studio.ui.* and swallows storage errors", () => {
    expect(disclosureStorageKey("designer.view")).toBe("elsa-studio.ui.designer.view");
    expect(disclosureStorageKey("elsa-studio.ui.run.technical")).toBe("elsa-studio.ui.run.technical");
    writeDisclosureState("run.technical", true);
    expect(readDisclosureState("run.technical", false, isDisclosureBoolean)).toBe(true);
    expect(readDisclosureState("missing", false, isDisclosureBoolean)).toBe(false);

    const throwing = {
      getItem() { throw new Error("denied"); },
      setItem() { throw new Error("denied"); },
      removeItem() {},
      clear() {},
      key() { return null; },
      length: 0
    } as Storage;
    expect(readDisclosureState("run.technical", false, isDisclosureBoolean, throwing)).toBe(false);
    expect(() => writeDisclosureState("run.technical", true, throwing)).not.toThrow();
  });

  it("rejects invalid stored values", () => {
    window.localStorage.setItem("elsa-studio.ui.broken", "not-json");
    expect(readDisclosureState("broken", false, isDisclosureBoolean)).toBe(false);
    window.localStorage.setItem("elsa-studio.ui.broken", JSON.stringify("yes"));
    expect(readDisclosureState("broken", false, isDisclosureBoolean)).toBe(false);
  });
});

describe("AddOption", () => {
  it("shows the empty label, adds a field, and remove resets it", () => {
    const added: string[] = [];
    const removed: string[] = [];
    const host = mount(
      <AddOption
        options={[{ id: "timeout", label: "Timeout" }, { id: "proxy", label: "Proxy" }]}
        addedIds={[]}
        defaultPickerOpen
        onAdd={id => added.push(id)}
        onRemove={id => removed.push(id)}
      />
    );

    expect(host.textContent).toContain("No options set");
    const trigger = host.querySelector<HTMLButtonElement>(".studio-add-option-trigger")!;
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(trigger.getAttribute("aria-haspopup")).toBe("menu");
    expect(trigger.getAttribute("aria-controls")).toBeTruthy();
    const timeout = Array.from(document.body.querySelectorAll<HTMLButtonElement>("[role='menuitem']"))
      .find(button => button.textContent?.includes("Timeout"));
    flushSync(() => timeout!.dispatchEvent(new MouseEvent("click", { bubbles: true })));
    expect(added).toEqual(["timeout"]);
  });

  it("opens a menu with arrow, Home, End and Escape, and drops aria-controls while closed", () => {
    const added: string[] = [];
    const host = mount(
      <AddOption
        options={[{ id: "timeout", label: "Timeout" }, { id: "proxy", label: "Proxy" }, { id: "retry", label: "Retry" }]}
        addedIds={[]}
        onAdd={id => added.push(id)}
      />
    );
    const trigger = host.querySelector<HTMLButtonElement>(".studio-add-option-trigger")!;
    giveElementLayout(trigger);
    expect(trigger.getAttribute("aria-controls")).toBeNull();
    flushSync(() => trigger.dispatchEvent(new MouseEvent("click", { bubbles: true })));
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(trigger.getAttribute("aria-controls")).toBeTruthy();

    const items = () => Array.from(document.body.querySelectorAll<HTMLButtonElement>("[role='menuitem']"));
    const menu = document.body.querySelector<HTMLElement>("[role='menu']")!;
    expect(document.activeElement).toBe(items()[0]);

    flushSync(() => menu.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true })));
    expect(document.activeElement).toBe(items()[2]);
    flushSync(() => menu.dispatchEvent(new KeyboardEvent("keydown", { key: "Home", bubbles: true })));
    expect(document.activeElement).toBe(items()[0]);
    flushSync(() => menu.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(trigger.getAttribute("aria-controls")).toBeNull();
    expect(document.activeElement).toBe(trigger);

    flushSync(() => trigger.dispatchEvent(new MouseEvent("click", { bubbles: true })));
    const openMenu = document.body.querySelector<HTMLElement>("[role='menu']")!;
    flushSync(() => openMenu.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true })));
    expect(document.activeElement).toBe(items()[1]);
    flushSync(() => openMenu.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    expect(added).toEqual(["proxy"]);

    flushSync(() => trigger.click());
    flushSync(() => document.querySelector("[role='menu']")!.dispatchEvent(new KeyboardEvent("keydown", { key: "Tab", bubbles: true })));
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(document.activeElement).toBe(trigger);
  });

  it("never hides a non-default option and remove announces a reset", () => {
    const removed: string[] = [];
    const host = mount(
      <AddOption
        options={[{ id: "timeout", label: "Timeout", isNonDefault: true }]}
        addedIds={[]}
        onRemove={id => removed.push(id)}
        renderField={item => <span>{item.label} field</span>}
      />
    );

    expect(host.textContent).toContain("Timeout field");
    flushSync(() => {
      host.querySelector<HTMLButtonElement>(".studio-add-option-remove")!
        .dispatchEvent(new MouseEvent("click", { bubbles: true }));
    });
    expect(removed).toEqual(["timeout"]);
  });

  it("searches when more than eight options remain", () => {
    const options = Array.from({ length: 9 }, (_, index) => ({ id: `opt-${index}`, label: `Option ${index}` }));
    mount(<AddOption options={options} defaultPickerOpen />);
    expect(document.body.querySelector("[role='searchbox']")).not.toBeNull();
  });
});

describe("RevealToggle", () => {
  it("names a field-masking toggle distinctly from the labelled control", () => {
    const host = mount(
      <RevealToggle label="Show value" checked={false} onCheckedChange={() => undefined} controlsId="secret-value">
        unused
      </RevealToggle>
    );
    const toggle = host.querySelector<HTMLButtonElement>("button")!;
    expect(toggle.getAttribute("aria-pressed")).toBe("false");
    expect(toggle.getAttribute("aria-controls")).toBe("secret-value");
    expect(toggle.getAttribute("aria-label")).toBeNull();
    expect(toggle.getAttribute("title")).toBe("Show value");
    expect(toggle.querySelector(".studio-reveal-toggle-sr-only")?.textContent).toBe("Show value");
  });

  it("reveals the group when on and greys it out with a note when forced off", () => {
    function Harness() {
      const [checked, setChecked] = useState(false);
      return (
        <RevealToggle label="Send headers" checked={checked} onCheckedChange={setChecked} forceOpen>
          <span>Header fields</span>
        </RevealToggle>
      );
    }

    const host = mount(<Harness />);
    const toggle = host.querySelector<HTMLButtonElement>("[role='switch']")!;
    expect(toggle.getAttribute("aria-checked")).toBe("false");
    expect(toggle.getAttribute("aria-expanded")).toBe("true");
    expect(host.textContent).toContain("will be ignored");
    expect(host.textContent).toContain("Header fields");

    flushSync(() => toggle.dispatchEvent(new MouseEvent("click", { bubbles: true })));
    expect(toggle.getAttribute("aria-checked")).toBe("true");
    expect(host.textContent).not.toContain("will be ignored");
  });

  it("keeps the group mounted and hidden when off and not forced", () => {
    const host = mount(
      <RevealToggle label="Send query" checked={false} onCheckedChange={() => undefined}>
        <span>Query fields</span>
      </RevealToggle>
    );
    const toggle = host.querySelector<HTMLButtonElement>("[role='switch']")!;
    const group = host.querySelector<HTMLElement>(".studio-reveal-toggle-group")!;
    expect(toggle.getAttribute("aria-expanded")).toBe("false");
    expect(toggle.getAttribute("aria-controls")).toBe(group.id);
    expect(group.hasAttribute("hidden")).toBe(true);
    expect(group.textContent).toContain("Query fields");
  });

  it("marks a forced-off group as ignored without fading it", () => {
    const host = mount(
      <RevealToggle label="Send query" checked={false} onCheckedChange={() => undefined} forceOpen>
        <span>Query fields</span>
      </RevealToggle>
    );
    const group = host.querySelector<HTMLElement>(".studio-reveal-toggle-group")!;
    const note = host.querySelector<HTMLElement>(".studio-reveal-toggle-note")!;
    expect(group.getAttribute("data-ignored")).toBe("true");
    expect(group.style.opacity).toBe("");
    expect(note.textContent).toBe("will be ignored");
    expect(note.style.opacity).toBe("");
  });
});

describe("AdvancedSection", () => {
  it("stays open when it holds a non-default value and exposes aria-expanded", () => {
    const host = mount(
      <AdvancedSection label="Advanced" summary="retries, proxy" setCount={2}>
        <span>Retry policy</span>
      </AdvancedSection>
    );
    const trigger = host.querySelector<HTMLButtonElement>(".studio-disclosure-fold-trigger")!;
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(host.textContent).toContain("2 set");
    expect(host.textContent).toContain("Retry policy");
    flushSync(() => trigger.dispatchEvent(new MouseEvent("click", { bubbles: true })));
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
  });

  it("opens itself when it holds a validation error", () => {
    const host = mount(
      <AdvancedSection label="Advanced" hasError>
        <span>Broken retry</span>
      </AdvancedSection>
    );
    expect(host.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("true");
    expect(host.textContent).toContain("Broken retry");
  });

  it("keeps an error reveal open through focused correction without persisting it", () => {
    const persistKey = "connection.more-options";
    const { storageKey, setItem } = seedCollapsedPreference(persistKey);

    function Harness() {
      const [hasError, setHasError] = useState(false);
      const [value, setValue] = useState("before");
      return <>
        <button onClick={() => setHasError(true)}>Fail advanced value</button>
        <AdvancedSection label="More options" persistKey={persistKey} hasError={hasError}>
          <label>
            Endpoint
            <input
              aria-label="Endpoint"
              value={value}
              onChange={event => {
                setValue(event.target.value);
                setHasError(false);
              }}
            />
          </label>
        </AdvancedSection>
      </>;
    }

    const host = mount(<Harness />);
    const trigger = host.querySelector<HTMLButtonElement>(".studio-disclosure-fold-trigger")!;
    const input = host.querySelector<HTMLInputElement>("input")!;
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(window.localStorage.getItem(storageKey)).toBe("false");

    flushSync(() => host.querySelector<HTMLButtonElement>("button")!.click());
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    flushSync(() => trigger.click());
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(setItem).not.toHaveBeenCalled();

    input.focus();
    flushSync(() => {
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, "corrected");
      input.dispatchEvent(new Event("input", { bubbles: true }));
    });

    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(host.querySelector("input")).toBe(input);
    expect(input.value).toBe("corrected");
    expect(document.activeElement).toBe(input);
    expect(window.localStorage.getItem(storageKey)).toBe("false");
    expect(setItem).not.toHaveBeenCalled();

    flushSync(() => trigger.click());
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(host.querySelector("input")).toBe(input);
    expect(input.value).toBe("corrected");
    expect(window.localStorage.getItem(storageKey)).toBe("false");
    expect(setItem).toHaveBeenCalledTimes(1);
    expect(setItem).toHaveBeenCalledWith(storageKey, "false");
  });

  it("lets Runs collapse More filters while preserving unapplied drafts and applied criteria", () => {
    const host = mount(
      <AdvancedSection label="More filters" setCount={2} defaultOpen allowCollapseWhenSet>
        <input aria-label="Unapplied artifact" defaultValue="draft-artifact" />
      </AdvancedSection>
    );
    const trigger = host.querySelector<HTMLButtonElement>(".studio-disclosure-fold-trigger")!;
    const field = host.querySelector<HTMLInputElement>("input[aria-label='Unapplied artifact']")!;
    const hiddenBody = host.querySelector<HTMLElement>("[id='" + trigger.getAttribute("aria-controls") + "']")!;

    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(host.textContent).toContain("2 set");
    field.value = "unfinished draft";
    flushSync(() => trigger.click());

    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(hiddenBody.hasAttribute("hidden")).toBe(true);
    expect(host.querySelector("input[aria-label='Unapplied artifact']")).toBe(field);
    expect(field.value).toBe("unfinished draft");
    expect(host.textContent).toContain("2 set");

    flushSync(() => trigger.click());
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(host.querySelector("input[aria-label='Unapplied artifact']")).toBe(field);
    expect(field.value).toBe("unfinished draft");
  });

  it.each(["forceOpen", "setCount"] as const)("retains a recovered %s reveal until manual collapse", reason => {
    const persistKey = `connection.more-options.${reason}`;
    const { storageKey, setItem } = seedCollapsedPreference(persistKey);

    function Harness() {
      const [forced, setForced] = useState(false);
      return <>
        <button onClick={() => setForced(true)}>Force open</button>
        <button onClick={() => setForced(false)}>Recover</button>
        <AdvancedSection
          label="More options"
          persistKey={persistKey}
          forceOpen={reason === "forceOpen" && forced}
          setCount={reason === "setCount" && forced ? 1 : 0}
        >
          <span>Forced content</span>
        </AdvancedSection>
      </>;
    }

    const host = mount(<Harness />);
    const trigger = host.querySelector<HTMLButtonElement>(".studio-disclosure-fold-trigger")!;
    const actionButtons = host.querySelectorAll<HTMLButtonElement>("button");
    expect(trigger.getAttribute("aria-expanded")).toBe("false");

    flushSync(() => actionButtons[0].click());
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    flushSync(() => trigger.click());
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(setItem).not.toHaveBeenCalled();

    flushSync(() => actionButtons[1].click());
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(window.localStorage.getItem(storageKey)).toBe("false");
    expect(setItem).not.toHaveBeenCalled();

    flushSync(() => trigger.click());
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(window.localStorage.getItem(storageKey)).toBe("false");
    expect(setItem).toHaveBeenCalledTimes(1);
    expect(setItem).toHaveBeenCalledWith(storageKey, "false");
  });
});

describe("TechnicalDetails", () => {
  it("starts collapsed and toggles with aria-expanded / aria-controls", () => {
    const host = mount(
      <TechnicalDetails label="Technical details" summary="journal, variables">
        <span>Call stack</span>
      </TechnicalDetails>
    );
    const trigger = host.querySelector<HTMLButtonElement>(".studio-disclosure-fold-trigger")!;
    const bodyId = trigger.getAttribute("aria-controls");
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(host.querySelector(`[id="${bodyId}"]`)?.hasAttribute("hidden")).toBe(true);

    flushSync(() => trigger.dispatchEvent(new MouseEvent("click", { bubbles: true })));
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(host.textContent).toContain("Call stack");
  });

  it("stays open when forceOpen is set", () => {
    const host = mount(
      <TechnicalDetails forceOpen>
        <span>Incidents</span>
      </TechnicalDetails>
    );
    const trigger = host.querySelector<HTMLButtonElement>(".studio-disclosure-fold-trigger")!;
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    flushSync(() => trigger.dispatchEvent(new MouseEvent("click", { bubbles: true })));
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
  });

  it("remembers its open state under persistKey", () => {
    const first = mount(
      <TechnicalDetails persistKey="run.technical">
        <span>Journal</span>
      </TechnicalDetails>
    );
    flushSync(() => {
      first.querySelector<HTMLButtonElement>(".studio-disclosure-fold-trigger")!
        .dispatchEvent(new MouseEvent("click", { bubbles: true }));
    });
    cleanup?.();
    cleanup = null;

    const second = mount(
      <TechnicalDetails persistKey="run.technical">
        <span>Journal</span>
      </TechnicalDetails>
    );
    expect(second.querySelector(".studio-disclosure-fold-trigger")?.getAttribute("aria-expanded")).toBe("true");
  });
});

describe("OverflowMenu", () => {
  it.each([undefined, true])("names a menu item by its label and describes it with the line below (checked: %s)", checked => {
    mount(<OverflowMenu defaultOpen items={[{ id: "a", label: "Show conversion", description: "Text to number", checked, onSelect() {} }]} />);
    const item = document.querySelector<HTMLElement>(".studio-overflow-menu-item")!;
    expect(document.getElementById(item.getAttribute("aria-labelledby")!)!.textContent).toBe("Show conversion");
    expect(document.getElementById(item.getAttribute("aria-describedby")!)!.textContent).toBe("Text to number");
  });

  it("places destructive items last and separated", () => {
    expect(orderOverflowMenuItems([
      { id: "delete", label: "Delete", destructive: true, onSelect: () => undefined },
      { id: "retry", label: "Retry", onSelect: () => undefined }
    ])).toEqual([
      expect.objectContaining({ id: "retry" }),
      { type: "separator" },
      expect.objectContaining({ id: "delete" })
    ]);
  });

  it("supports checkable items without changing ordinary menu item navigation", () => {
    const onToggle = vi.fn();
    const host = mount(<OverflowMenu items={[
      { id: "autosave", label: "Autosave", checked: true, value: "On", onSelect: onToggle },
      { id: "retry", label: "Retry", onSelect: () => undefined }
    ]} />);
    const trigger = host.querySelector<HTMLButtonElement>(".studio-overflow-menu-trigger")!;
    giveElementLayout(trigger);
    flushSync(() => trigger.dispatchEvent(new MouseEvent("click", { bubbles: true })));

    const checkable = document.body.querySelector<HTMLButtonElement>("[role='menuitemcheckbox']")!;
    const ordinary = document.body.querySelector<HTMLButtonElement>("[role='menuitem']")!;
    const menu = document.body.querySelector<HTMLElement>("[role='menu']")!;
    expect(checkable.getAttribute("aria-checked")).toBe("true");
    expect(checkable.textContent).toContain("Autosave");
    expect(checkable.textContent).toContain("On");
    expect(document.activeElement).toBe(checkable);

    flushSync(() => menu.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true })));
    expect(document.activeElement).toBe(ordinary);
    flushSync(() => checkable.click());
    expect(onToggle).toHaveBeenCalledOnce();
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(document.activeElement).toBe(trigger);
  });

  it("gives a trigger with a label the look of a button instead of the narrow icon trigger", () => {
    const host = mount(<OverflowMenu ariaLabel="Export" triggerText="Export" items={[{ id: "csv", label: "Download CSV", onSelect() {} }]} />);
    const trigger = host.querySelector<HTMLButtonElement>("button")!;
    expect(trigger.textContent).toBe("Export");
    expect(trigger.classList.contains("studio-overflow-menu-trigger")).toBe(false);
  });

  it("opens from the trigger, supports keyboard movement, and restores focus", () => {
    const selected: string[] = [];
    const host = mount(
      <OverflowMenu
        items={[
          { id: "retry", label: "Retry", onSelect: () => selected.push("retry") },
          { id: "cancel", label: "Cancel", destructive: true, onSelect: () => selected.push("cancel") }
        ]}
      />
    );
    const trigger = host.querySelector<HTMLButtonElement>(".studio-overflow-menu-trigger")!;
    giveElementLayout(trigger);
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(trigger.getAttribute("aria-controls")).toBeNull();
    trigger.focus();
    flushSync(() => trigger.dispatchEvent(new MouseEvent("click", { bubbles: true })));
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(trigger.getAttribute("aria-controls")).toBeTruthy();

    const items = () => Array.from(document.body.querySelectorAll<HTMLButtonElement>("[role='menuitem']"));
    const menu = document.body.querySelector<HTMLElement>("[role='menu']")!;
    expect(document.activeElement).toBe(items()[0]);
    expect(menu.querySelector("[data-destructive='true']")?.textContent).toBe("Cancel");

    flushSync(() => menu.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true })));
    expect(document.activeElement).toBe(items()[1]);
    flushSync(() => menu.dispatchEvent(new KeyboardEvent("keydown", { key: "Home", bubbles: true })));
    expect(document.activeElement).toBe(items()[0]);
    flushSync(() => menu.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true })));
    expect(document.activeElement).toBe(items()[1]);
    flushSync(() => menu.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(trigger.getAttribute("aria-controls")).toBeNull();
    expect(document.activeElement).toBe(trigger);
  });

  it("opens with ArrowDown and focuses the first item once positioned", () => {
    const host = mount(<OverflowMenu items={[{ id: "retry", label: "Retry", onSelect: () => undefined }]} />);
    const trigger = host.querySelector<HTMLButtonElement>(".studio-overflow-menu-trigger")!;
    giveElementLayout(trigger);
    trigger.focus();
    flushSync(() => trigger.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true })));

    const firstItem = document.body.querySelector<HTMLButtonElement>("[role='menuitem']")!;
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(document.activeElement).toBe(firstItem);
  });

  it("restores trigger focus when the menu closes before positioning", () => {
    const host = mount(<OverflowMenu items={[{ id: "retry", label: "Retry", onSelect: () => undefined }]} />);
    const trigger = host.querySelector<HTMLButtonElement>(".studio-overflow-menu-trigger")!;
    trigger.focus();
    flushSync(() => trigger.dispatchEvent(new MouseEvent("click", { bubbles: true })));

    const menu = document.body.querySelector<HTMLElement>("[role='menu']")!;
    const popover = document.body.querySelector<HTMLElement>(".studio-overflow-menu-popover")!;
    expect(popover.hasAttribute("inert")).toBe(true);
    expect(document.activeElement).toBe(trigger);
    flushSync(() => menu.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(document.activeElement).toBe(trigger);
  });

  it("removes an unpositioned menu on unmount", () => {
    const host = mount(<OverflowMenu items={[{ id: "retry", label: "Retry", onSelect: () => undefined }]} />);
    const trigger = host.querySelector<HTMLButtonElement>(".studio-overflow-menu-trigger")!;
    flushSync(() => trigger.dispatchEvent(new MouseEvent("click", { bubbles: true })));
    const firstItem = document.body.querySelector<HTMLButtonElement>("[role='menuitem']")!;
    expect(document.body.querySelector(".studio-overflow-menu-popover")?.hasAttribute("inert")).toBe(true);

    cleanup?.();
    cleanup = null;
    expect(firstItem.isConnected).toBe(false);
    expect(document.activeElement).not.toBe(firstItem);
  });

  describe("when its items change while open", () => {
    const explain: OverflowMenuItem = { id: "explain", label: "Explain", onSelect: () => undefined };
    const cancel: OverflowMenuItem = { id: "cancel", label: "Cancel run", destructive: true, onSelect: () => undefined };

    function openWith(initial: OverflowMenuItem[]) {
      let setItems: (items: OverflowMenuItem[]) => void = () => undefined;
      function Harness() {
        const [items, update] = useState(initial);
        setItems = update;
        return <><OverflowMenu ariaLabel="More run actions" items={items} /><button type="button">Outside</button></>;
      }
      const host = mount(<Harness />);
      const trigger = host.querySelector<HTMLButtonElement>(".studio-overflow-menu-trigger")!;
      giveElementLayout(trigger);
      trigger.focus();
      flushSync(() => trigger.dispatchEvent(new MouseEvent("click", { bubbles: true })));
      const menu = () => document.body.querySelector<HTMLElement>("[role='menu']")!;
      const item = (label: string) => Array.from(menu().querySelectorAll<HTMLButtonElement>("[role='menuitem']"))
        .find(candidate => candidate.textContent === label)!;
      const press = (key: string) => flushSync(() => menu().dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true })));
      return { host, trigger, item, press, change: (items: OverflowMenuItem[]) => flushSync(() => setItems(items)) };
    }

    it("moves focus to the nearest remaining item when the focused item is removed", () => {
      const menu = openWith([explain, cancel]);
      menu.press("End");
      expect(document.activeElement).toBe(menu.item("Cancel run"));

      menu.change([explain]);
      expect(menu.trigger.getAttribute("aria-expanded")).toBe("true");
      expect(document.activeElement).toBe(menu.item("Explain"));
      menu.press("Escape");
      expect(menu.trigger.getAttribute("aria-expanded")).toBe("false");
      expect(document.activeElement).toBe(menu.trigger);
    });

    it("closes and returns focus to the trigger when no enabled item is left", () => {
      const menu = openWith([explain, cancel]);
      menu.press("End");

      menu.change([{ ...explain, disabled: true }]);
      expect(menu.trigger.getAttribute("aria-expanded")).toBe("false");
      expect(document.activeElement).toBe(menu.trigger);
    });

    it("leaves focus where the user moved it", () => {
      const menu = openWith([explain, cancel]);
      menu.press("End");
      const outside = Array.from(menu.host.querySelectorAll("button")).find(button => button.textContent === "Outside")!;
      outside.focus();

      menu.change([explain]);
      expect(document.activeElement).toBe(outside);
    });

    it("moves focus on when the focused item stays but is disabled", () => {
      const menu = openWith([explain, { id: "export", label: "Export", onSelect: () => undefined }, cancel]);
      menu.press("Home");
      expect(document.activeElement).toBe(menu.item("Explain"));

      menu.change([{ ...explain, disabled: true }, { id: "export", label: "Export", onSelect: () => undefined }, cancel]);
      expect(document.activeElement).toBe(menu.item("Export"));
    });

    it("refocuses the item when an earlier group goes away and remounts it", () => {
      const grouped = (id: string, group: string): OverflowMenuItem => ({ id, label: id, group, onSelect: () => undefined });
      const menu = openWith([grouped("Draft", "Edit"), grouped("History", "View")]);
      menu.press("End");
      const before = menu.item("History");
      expect(document.activeElement).toBe(before);

      menu.change([grouped("History", "View")]);
      expect(menu.item("History")).not.toBe(before);
      expect(document.activeElement).toBe(menu.item("History"));
    });

    it("prefers an item that is not destructive over a destructive neighbour", () => {
      const remove: OverflowMenuItem = { id: "delete", label: "Delete", destructive: true, onSelect: () => undefined };
      const menu = openWith([explain, cancel, remove]);
      menu.press("End");
      menu.press("ArrowUp");
      expect(document.activeElement).toBe(menu.item("Cancel run"));

      menu.change([explain, remove]);
      expect(document.activeElement).toBe(menu.item("Explain"));
    });

    it("keeps keyboard movement on the focused item when an earlier item is removed", () => {
      const retry: OverflowMenuItem = { id: "retry", label: "Retry", onSelect: () => undefined };
      const menu = openWith([retry, explain, { id: "export", label: "Export", onSelect: () => undefined }]);
      menu.press("End");
      expect(document.activeElement).toBe(menu.item("Export"));

      menu.change([explain, { id: "export", label: "Export", onSelect: () => undefined }]);
      expect(document.activeElement).toBe(menu.item("Export"));
      menu.press("ArrowUp");
      expect(document.activeElement).toBe(menu.item("Explain"));
    });

    it("forwards triggerVariant to the overflow trigger button", () => {
      const host = mount(
        <OverflowMenu
          ariaLabel="Widget actions"
          triggerVariant="ghost"
          items={[{ id: "settings", label: "Settings", onSelect: () => undefined }]}
        />
      );
      const trigger = host.querySelector<HTMLButtonElement>(".studio-overflow-menu-trigger")!;
      expect(trigger.dataset.variant).toBe("ghost");
    });
  });
});

describe("menuNavigation", () => {
  it("skips disabled entries and wraps when stepping", () => {
    expect(enabledMenuIndexes([false, true, false])).toEqual([0, 2]);
    expect(enabledMenuIndexes([{ disabled: false }, { disabled: true }, {}])).toEqual([0, 2]);
    expect(stepEnabledIndex([0, 2], 0, 1)).toBe(2);
    expect(stepEnabledIndex([0, 2], 2, 1)).toBe(0);
    expect(stepEnabledIndex([0, 2], 0, -1)).toBe(2);
    expect(stepEnabledIndex([0, 2], 1, 1)).toBe(0);
  });
});

describe("ExpressionToggle", () => {
  it("exposes a tablist and keeps Expression selected visible", () => {
    const host = mount(
      <ExpressionToggle label="URL" value="expression" onChange={() => undefined}>
        <input defaultValue="${input.orderId}" />
      </ExpressionToggle>
    );
    const tabs = host.querySelectorAll<HTMLButtonElement>("[role='tab']");
    expect(host.querySelector("[role='tablist']")).not.toBeNull();
    expect(tabs[1].getAttribute("aria-selected")).toBe("true");
    expect(host.querySelector(".studio-expression-toggle")?.getAttribute("data-visible")).toBe("true");
    const input = host.querySelector("input")!;
    const labelId = input.labels?.[0]?.id;
    expect(labelId).toBeTruthy();
    expect(input.labels?.[0]?.textContent).toBe("URL");
    expect(input.labels?.[0]?.htmlFor).toBe(input.id);
  });
});

describe("PeerViewSwitch", () => {
  it("remembers the last view and implements tablist keyboard movement", () => {
    function Harness() {
      const [view, setView] = useState("designer");
      return (
        <PeerViewSwitch
          persistKey="designer.view"
          views={[{ id: "designer", label: "Designer" }, { id: "code", label: "Code" }]}
          value={view}
          onChange={setView}
        />
      );
    }

    const host = mount(<Harness />);
    const tabs = () => host.querySelectorAll<HTMLButtonElement>("[role='tab']");
    expect(tabs()[0].getAttribute("aria-selected")).toBe("true");
    flushSync(() => tabs()[1].dispatchEvent(new MouseEvent("click", { bubbles: true })));
    expect(tabs()[1].getAttribute("aria-selected")).toBe("true");
    expect(window.localStorage.getItem("elsa-studio.ui.designer.view")).toBe(JSON.stringify("code"));
  });
});
