import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioOrganizeSection, StudioOrganizeSidebar, type StudioOrganizeItem } from "../layout/OrganizeSidebar";
import { StudioCollectionPage } from "../templates/CollectionPage";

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
  return host;
}

describe("StudioOrganizeSidebar & StudioOrganizeSection", () => {
  it("renders stacked sections with micro-headers, actions, color dots, tabular counts, and keyboard navigation", () => {
    const onSelect = vi.fn();
    const onCreateTag = vi.fn();
    const items: StudioOrganizeItem[] = [
      { id: "billing", label: "Billing", count: 12, dotColor: "var(--studio-accent)", selected: true, onSelect: () => onSelect("billing") },
      { id: "ops", label: "Operations", count: 4, dotColor: "var(--studio-success)", onSelect: () => onSelect("ops") },
      { id: "urgent", label: "Urgent", count: 1, onSelect: () => onSelect("urgent") }
    ];

    const host = mount(
      <StudioOrganizeSidebar label="Organize workflows">
        <StudioOrganizeSection title="Folders">
          <div data-testid="custom-tree">Folder tree</div>
        </StudioOrganizeSection>
        <StudioOrganizeSection
          title="Tags"
          actions={<button type="button" onClick={onCreateTag}>Create tag</button>}
          items={items}
        />
      </StudioOrganizeSidebar>
    );

    const sidebar = host.querySelector(".studio-organize-sidebar")!;
    expect(sidebar.getAttribute("role")).toBe("region");
    expect(sidebar.getAttribute("aria-label")).toBe("Organize workflows");
    expect([...host.querySelectorAll(".studio-organize-section-title")].map(el => el.textContent)).toEqual(["Folders", "Tags"]);
    expect(host.querySelector('[data-testid="custom-tree"]')?.textContent).toBe("Folder tree");

    const listbox = host.querySelector<HTMLElement>('[role="listbox"]')!;
    expect(listbox.getAttribute("aria-multiselectable")).toBeNull();
    const options = [...listbox.querySelectorAll<HTMLButtonElement>('[role="option"]')];
    expect(options).toHaveLength(3);
    expect(options[0].getAttribute("aria-selected")).toBe("true");
    expect(options[0].tabIndex).toBe(0);
    expect(options[1].tabIndex).toBe(-1);
    expect(options[0].querySelector(".studio-organize-item-dot")).not.toBeNull();
    expect(options[0].querySelector(".studio-organize-item-count")?.textContent).toBe("12");
    expect(options[2].querySelector(".studio-organize-item-dot")).toBeNull();

    options[0].focus();
    flushSync(() => listbox.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true })));
    expect(document.activeElement).toBe(options[1]);

    flushSync(() => listbox.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true })));
    expect(document.activeElement).toBe(options[2]);

    flushSync(() => listbox.dispatchEvent(new KeyboardEvent("keydown", { key: "Home", bubbles: true })));
    expect(document.activeElement).toBe(options[0]);

    flushSync(() => listbox.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true })));
    expect(document.activeElement).toBe(options[2]);

    flushSync(() => listbox.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowUp", bubbles: true })));
    expect(document.activeElement).toBe(options[1]);

    flushSync(() => options[1].click());
    expect(onSelect).toHaveBeenCalledWith("ops");
  });

  it("renders a compact empty state with an optional inline action when items are empty", () => {
    const onCreate = vi.fn();
    const host = mount(
      <StudioOrganizeSidebar>
        <StudioOrganizeSection
          title="Tags"
          items={[]}
          empty={{ label: "No tags yet", action: { label: "Create", onClick: onCreate } }}
        />
      </StudioOrganizeSidebar>
    );

    const sidebar = host.querySelector(".studio-organize-sidebar")!;
    expect(sidebar.getAttribute("role")).toBeNull();
    expect(sidebar.getAttribute("aria-label")).toBeNull();
    expect(host.querySelector('[role="listbox"]')).toBeNull();
    expect(host.querySelector(".studio-organize-empty-label")?.textContent).toBe("No tags yet");
    const createButton = host.querySelector<HTMLButtonElement>(".studio-organize-empty button")!;
    expect(createButton.textContent).toBe("Create");
    flushSync(() => createButton.click());
    expect(onCreate).toHaveBeenCalledOnce();
  });

  it("supports accessible multi-selection on StudioOrganizeSection for tag filtering", () => {
    function MultiSelectHarness() {
      const [selected, setSelected] = React.useState<Set<string>>(() => new Set(["billing"]));
      const toggle = (id: string) => setSelected(current => {
        const next = new Set(current);
        if (next.has(id)) next.delete(id);
        else next.add(id);
        return next;
      });
      return (
        <StudioOrganizeSidebar label="Organize workflows">
          <StudioOrganizeSection
            title="Tags"
            multiSelect
            items={[
              { id: "billing", label: "Billing", selected: selected.has("billing"), onSelect: () => toggle("billing") },
              { id: "ops", label: "Operations", selected: selected.has("ops"), onSelect: () => toggle("ops") }
            ]}
          />
        </StudioOrganizeSidebar>
      );
    }

    const host = mount(<MultiSelectHarness />);
    const listbox = host.querySelector<HTMLElement>('[role="listbox"]')!;
    expect(listbox.getAttribute("aria-multiselectable")).toBe("true");
    const options = [...listbox.querySelectorAll<HTMLButtonElement>('[role="option"]')];
    expect(options.map(option => option.getAttribute("aria-selected"))).toEqual(["true", "false"]);

    options[1].focus();
    flushSync(() => options[1].click());
    expect(options.map(option => option.getAttribute("aria-selected"))).toEqual(["true", "true"]);
    expect(document.activeElement).toBe(options[1]);
  });

  it("closes the mobile CollectionAside drawer and restores focus to its toggle when selecting an organize item", () => {
    function AsideHarness() {
      const [folder, setFolder] = React.useState("All");
      return (
        <StudioCollectionPage
          title="Workflows"
          resource={{ singular: "workflow", plural: "workflows" }}
          items={[{ id: "1", name: "Order intake" }]}
          getKey={item => item.id}
          loading={false}
          onRefresh={() => {}}
          empty={{ icon: null, description: "None yet." }}
          columns={[{ id: "name", header: "Name", render: item => item.name }]}
          aside={{
            label: "Organize",
            value: folder,
            content: close => (
              <StudioOrganizeSidebar label="Organize workflows">
                <StudioOrganizeSection
                  title="Folders"
                  items={[
                    { id: "all", label: "All", selected: folder === "All", onSelect: () => { setFolder("All"); close(); } },
                    { id: "finance", label: "Finance", selected: folder === "Finance", onSelect: () => { setFolder("Finance"); close(); } }
                  ]}
                />
              </StudioOrganizeSidebar>
            )
          }}
        />
      );
    }

    const host = mount(<AsideHarness />);
    const toggle = host.querySelector<HTMLButtonElement>(".studio-collection-aside-toggle")!;
    expect(toggle.getAttribute("aria-expanded")).toBe("false");

    flushSync(() => toggle.click());
    expect(toggle.getAttribute("aria-expanded")).toBe("true");

    const financeOption = [...host.querySelectorAll<HTMLButtonElement>('[role="option"]')].find(option => option.textContent === "Finance")!;
    financeOption.focus();
    flushSync(() => financeOption.click());

    expect(toggle.getAttribute("aria-expanded")).toBe("false");
    expect(toggle.textContent).toContain("Organize: Finance");
    expect(document.activeElement).toBe(toggle);
  });
});
