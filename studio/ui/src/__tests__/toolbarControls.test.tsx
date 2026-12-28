import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioActiveFiltersBar, type StudioActiveFilterChip } from "../layout/ActiveFiltersBar";
import { StudioToolbarMenu, StudioToolbarSelect } from "../layout/ToolbarControls";

let unmount: (() => void) | null = null;
afterEach(() => {
  unmount?.();
  unmount = null;
});

function mount(element: React.ReactNode) {
  const host = document.body.appendChild(document.createElement("div"));
  const root = createRoot(host);
  unmount = () => {
    flushSync(() => root.unmount());
    host.remove();
  };
  flushSync(() => root.render(element));
  return {
    host,
    rerender: (next: React.ReactNode) => flushSync(() => root.render(next))
  };
}

describe("StudioToolbarSelect", () => {
  const options = [
    { value: "active", label: "Active" },
    { value: "revoked", label: "Revoked" }
  ];

  it("renders a labelled compact select with optional allLabel and active state", () => {
    const onChange = vi.fn();
    const { host, rerender } = mount(
      <StudioToolbarSelect label="Status" value="" options={options} allLabel="All" onChange={onChange} />
    );

    const wrapper = host.querySelector<HTMLElement>(".studio-toolbar-select")!;
    const select = host.querySelector<HTMLSelectElement>("select")!;
    expect(select.labels?.[0]?.textContent).toBe("Status");
    expect(wrapper.querySelector(".studio-toolbar-select-value")?.textContent).toBe("All");
    expect(wrapper.dataset.active).toBeUndefined();
    expect([...select.options].map(option => [option.value, option.textContent])).toEqual([
      ["", "All"],
      ["active", "Active"],
      ["revoked", "Revoked"]
    ]);

    flushSync(() => {
      select.value = "active";
      select.dispatchEvent(new Event("change", { bubbles: true }));
    });
    expect(onChange).toHaveBeenCalledWith("active");

    rerender(<StudioToolbarSelect label="Status" value="active" options={options} allLabel="All" onChange={onChange} />);
    expect(wrapper.querySelector(".studio-toolbar-select-value")?.textContent).toBe("Active");
    expect(wrapper.dataset.active).toBe("true");
  });

  it("omits an empty option when allLabel is omitted and respects disabled", () => {
    const { host } = mount(
      <StudioToolbarSelect label="Sort" value="active" options={options} disabled onChange={() => {}} />
    );
    const wrapper = host.querySelector<HTMLElement>(".studio-toolbar-select")!;
    const select = host.querySelector<HTMLSelectElement>("select")!;
    expect([...select.options].map(option => option.value)).toEqual(["active", "revoked"]);
    expect(select.disabled).toBe(true);
    expect(wrapper.dataset.disabled).toBe("true");
    expect(wrapper.dataset.active).toBeUndefined();
  });
});

describe("StudioToolbarMenu", () => {
  it("opens on click or ArrowDown, supports keyboard navigation and Escape focus return", () => {
    const onDefault = vi.fn();
    const onMine = vi.fn();
    const onDelete = vi.fn();
    const { host } = mount(
      <StudioToolbarMenu
        label="Views"
        valueLabel="Default"
        align="end"
        items={[
          { id: "default", label: "Default", selection: { type: "radio", checked: true }, onSelect: onDefault },
          { id: "mine", label: "My views", selection: { type: "radio", checked: false }, onSelect: onMine },
          { type: "separator" },
          { id: "delete", label: "Delete view", destructive: true, onSelect: onDelete }
        ]}
      />
    );

    const trigger = host.querySelector<HTMLButtonElement>("button")!;
    expect(trigger.getAttribute("aria-label")).toBe("Views: Default");
    expect(trigger.getAttribute("aria-haspopup")).toBe("menu");

    flushSync(() => {
      trigger.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
    });
    const menu = document.querySelector<HTMLElement>('[role="menu"][aria-label="Views"]');
    expect(menu).not.toBeNull();
    const items = [...menu!.querySelectorAll<HTMLButtonElement>('[role^="menuitem"]')];
    expect(items.map(item => item.textContent)).toEqual(["Default", "My views", "Delete view"]);
    expect(menu!.querySelectorAll('[role="separator"]')).toHaveLength(1);

    flushSync(() => {
      menu!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
    });
    expect(document.activeElement).toBe(items[1]);

    flushSync(() => {
      menu!.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true }));
    });
    expect(document.activeElement).toBe(items[2]);

    flushSync(() => {
      menu!.dispatchEvent(new KeyboardEvent("keydown", { key: "Home", bubbles: true }));
    });
    expect(document.activeElement).toBe(items[0]);

    flushSync(() => {
      menu!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
    expect(document.querySelector('[role="menu"]')).toBeNull();
    expect(document.activeElement).toBe(trigger);

    flushSync(() => trigger.click());
    const mine = document.querySelectorAll<HTMLButtonElement>('[role="menuitemradio"]')[1];
    flushSync(() => mine.click());
    expect(onMine).toHaveBeenCalledOnce();
    expect(document.querySelector('[role="menu"]')).toBeNull();
  });
});

describe("StudioActiveFiltersBar", () => {
  it("renders nothing when empty and restores focus to next, previous, and restoreFocusTo across actual rerenders", () => {
    function Harness() {
      const triggerRef = React.useRef<HTMLButtonElement>(null);
      const [items, setItems] = React.useState([
        { id: "status", label: "Status: Running" },
        { id: "env", label: "Env: Prod" },
        { id: "tag", label: "Tag: Billing" }
      ]);
      const chips: StudioActiveFilterChip[] = items.map(item => ({
        ...item,
        onRemove: () => setItems(current => current.filter(candidate => candidate.id !== item.id))
      }));
      return (
        <div>
          <button ref={triggerRef} type="button">Filters</button>
          <StudioActiveFiltersBar
            chips={chips}
            onClearAll={() => setItems([])}
            restoreFocusTo={triggerRef}
          />
        </div>
      );
    }

    const { host } = mount(<Harness />);
    const trigger = host.querySelector<HTMLButtonElement>("button")!;
    const removeButton = (label: string) => host.querySelector<HTMLButtonElement>(`button[aria-label="Remove ${label}"]`);

    // Removing the first chip via Backspace moves focus to the next chip ("Env: Prod").
    removeButton("Status: Running")!.focus();
    flushSync(() => {
      removeButton("Status: Running")!.dispatchEvent(new KeyboardEvent("keydown", { key: "Backspace", bubbles: true }));
    });
    expect(removeButton("Status: Running")).toBeNull();
    expect(document.activeElement).toBe(removeButton("Env: Prod"));

    // Removing the last-positioned chip ("Tag: Billing") via Delete moves focus to the previous chip ("Env: Prod").
    removeButton("Tag: Billing")!.focus();
    flushSync(() => {
      removeButton("Tag: Billing")!.dispatchEvent(new KeyboardEvent("keydown", { key: "Delete", bubbles: true }));
    });
    expect(removeButton("Tag: Billing")).toBeNull();
    expect(document.activeElement).toBe(removeButton("Env: Prod"));

    // Removing the final remaining chip restores focus to restoreFocusTo instead of dropping to document.body.
    flushSync(() => {
      removeButton("Env: Prod")!.dispatchEvent(new KeyboardEvent("keydown", { key: "Backspace", bubbles: true }));
    });
    expect(host.querySelector(".studio-active-filters")).toBeNull();
    expect(document.activeElement).toBe(trigger);
  });

  it("restores focus deterministically on Clear all and last-chip removal when restoreFocusTo is omitted", () => {
    function StandaloneHarness({ unmountWhenEmpty = false }: { unmountWhenEmpty?: boolean }) {
      const [items, setItems] = React.useState([
        { id: "status", label: "Status: Running" },
        { id: "tag", label: "Tag: Billing" }
      ]);
      const chips: StudioActiveFilterChip[] = items.map(item => ({
        ...item,
        onRemove: () => setItems(current => current.filter(candidate => candidate.id !== item.id))
      }));
      return (
        <div>
          <div className="toolbar">
            <input type="search" aria-label="Search" />
            <button type="button">Add filter</button>
          </div>
          {!unmountWhenEmpty || chips.length > 0 ? (
            <StudioActiveFiltersBar chips={chips} onClearAll={() => setItems([])} />
          ) : null}
          <button type="button">After</button>
        </div>
      );
    }

    const { host, rerender } = mount(<StandaloneHarness />);
    const addFilter = [...host.querySelectorAll("button")].find(button => button.textContent === "Add filter")!;
    const clearAll = [...host.querySelectorAll("button")].find(button => button.textContent === "Clear all")!;

    clearAll.focus();
    flushSync(() => clearAll.click());
    expect(host.querySelector(".studio-active-filters")).toBeNull();
    expect(document.activeElement).toBe(addFilter);

    // Also restores focus when a parent unmounts StudioActiveFiltersBar conditionally on becoming empty.
    rerender(<StandaloneHarness key="unmount" unmountWhenEmpty />);
    const addFilter2 = [...host.querySelectorAll("button")].find(button => button.textContent === "Add filter")!;
    const clearAll2 = [...host.querySelectorAll("button")].find(button => button.textContent === "Clear all")!;
    clearAll2.focus();
    flushSync(() => clearAll2.click());
    expect(host.querySelector(".studio-active-filters")).toBeNull();
    expect(document.activeElement).toBe(addFilter2);

    // Also restores focus on final-chip keyboard removal without restoreFocusTo.
    rerender(<StandaloneHarness key="last-chip" />);
    const addFilter3 = [...host.querySelectorAll("button")].find(button => button.textContent === "Add filter")!;
    const removeStatus3 = host.querySelector<HTMLButtonElement>('button[aria-label="Remove Status: Running"]')!;
    removeStatus3.focus();
    flushSync(() => removeStatus3.dispatchEvent(new KeyboardEvent("keydown", { key: "Backspace", bubbles: true })));
    const removeTag3 = host.querySelector<HTMLButtonElement>('button[aria-label="Remove Tag: Billing"]')!;
    expect(document.activeElement).toBe(removeTag3);
    flushSync(() => removeTag3.dispatchEvent(new KeyboardEvent("keydown", { key: "Delete", bubbles: true })));
    expect(host.querySelector(".studio-active-filters")).toBeNull();
    expect(document.activeElement).toBe(addFilter3);
  });
});
