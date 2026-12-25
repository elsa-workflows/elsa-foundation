import React, { useState } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { StudioAlert, StudioDataGrid, StudioPageHeader, StudioResultState, type StudioTabItem, StudioTabPanel, StudioTabs } from "@elsa-workflows/studio-ui";

let container: HTMLDivElement;
let root: Root;

beforeEach(() => {
  container = document.createElement("div");
  document.body.appendChild(container);
  root = createRoot(container);
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
});

function render(node: React.ReactNode) {
  flushSync(() => root.render(node));
}

function fireKey(element: Element, key: string) {
  flushSync(() => {
    element.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true }));
  });
}

function tabs(): HTMLButtonElement[] {
  return Array.from(container.querySelectorAll<HTMLButtonElement>('[role="tab"]'));
}

describe("StudioTabs keyboard navigation", () => {
  const items: StudioTabItem[] = [
    { id: "one", label: "One" },
    { id: "two", label: "Two" },
    { id: "three", label: "Three" }
  ];

  function ControlledTabs() {
    const [active, setActive] = useState("one");
    return <StudioTabs tabs={items} activeTab={active} onSelect={setActive} ariaLabel="Sections" />;
  }

  it("applies roving tabindex so only the active tab is in the tab order", () => {
    render(<ControlledTabs />);
    expect(tabs().map(tab => tab.tabIndex)).toEqual([0, -1, -1]);
    expect(tabs()[0].getAttribute("aria-selected")).toBe("true");
    expect(tabs().map(tab => tab.title)).toEqual(["One", "Two", "Three"]);
  });

  it("links each tab to its panel via aria-controls / id", () => {
    render(<ControlledTabs />);
    const [first] = tabs();
    const panelId = first.getAttribute("aria-controls");
    expect(panelId).toBeTruthy();
    expect(first.id).toBeTruthy();
    expect(first.id).not.toBe(panelId);
  });

  it("accepts a caller-owned base id that links a composed StudioTabPanel", () => {
    render(
      <>
        <StudioTabs
          baseId="activity-inspector"
          tabs={items}
          activeTab="one"
          onSelect={() => {}}
          ariaLabel="Sections"
          className="activity-tabs"
        />
        <StudioTabPanel baseId="activity-inspector" index={0}>First panel</StudioTabPanel>
        <StudioTabPanel baseId="activity-inspector" index={1} hidden>Second panel</StudioTabPanel>
      </>
    );

    const [first] = tabs();
    const panel = container.querySelector<HTMLElement>("[role='tabpanel']")!;
    expect(first.getAttribute("aria-controls")).toBe(panel.id);
    expect(panel.getAttribute("aria-labelledby")).toBe(first.id);
    expect(panel.tabIndex).toBe(0);
    expect(container.querySelector("[role='tablist']")?.classList).toContain("activity-tabs");
    expect(container.querySelectorAll<HTMLElement>("[role='tabpanel']")[1].hidden).toBe(true);
  });

  it("keeps tab ids unique when multiple tabs control the same panel", () => {
    const sharedPanelTabs: StudioTabItem[] = [
      { id: "inputs", label: "Inputs", panelIndex: 1 },
      { id: "outputs", label: "Outputs", panelIndex: 1 },
      { id: "outcomes", label: "Outcomes", panelIndex: 1 }
    ];
    render(<StudioTabs baseId="activity" tabs={sharedPanelTabs} activeTab="inputs" onSelect={() => {}} ariaLabel="Sections" />);

    const [inputs, outputs, outcomes] = tabs();
    expect(new Set([inputs.id, outputs.id, outcomes.id]).size).toBe(3);
    expect(new Set([inputs.getAttribute("aria-controls"), outputs.getAttribute("aria-controls"), outcomes.getAttribute("aria-controls")]).size).toBe(1);
  });

  it("marks optional tab icons decorative and omits unavailable panel links", () => {
    const iconTabs: StudioTabItem[] = [
      { id: "designer", label: "Designer", icon: <svg aria-label="Decorative icon" />, panelIndex: null }
    ];
    render(<StudioTabs tabs={iconTabs} activeTab="designer" onSelect={() => {}} ariaLabel="Editor views" />);

    const [designer] = tabs();
    expect(designer.hasAttribute("aria-controls")).toBe(false);
    expect(designer.querySelector(".studio-tab-icon")?.getAttribute("aria-hidden")).toBe("true");
    expect(designer.textContent).toBe("Designer");
  });

  it("gives tabs whose ids differ only in punctuation distinct element ids", () => {
    // Element ids are keyed on position, not the (sanitized) tab id, so path-like ids that would
    // collapse under a lossy `[^a-zA-Z0-9_-] -> '-'` sanitization stay unique and correctly wired.
    const punctuated: StudioTabItem[] = [
      { id: "src/a.ts", label: "A" },
      { id: "src/a-ts", label: "B" }
    ];
    render(<StudioTabs tabs={punctuated} activeTab="src/a.ts" onSelect={() => {}} ariaLabel="Files" />);
    const [first, second] = tabs();
    expect(first.id).not.toBe(second.id);
    expect(first.getAttribute("aria-controls")).not.toBe(second.getAttribute("aria-controls"));
  });

  it("selects the next tab with ArrowRight and wraps at the end", () => {
    render(<ControlledTabs />);
    const list = container.querySelector('[role="tablist"]')!;

    fireKey(list, "ArrowRight");
    expect(tabs().map(tab => tab.getAttribute("aria-selected"))).toEqual(["false", "true", "false"]);
    expect(tabs().map(tab => tab.tabIndex)).toEqual([-1, 0, -1]);

    fireKey(list, "ArrowRight");
    fireKey(list, "ArrowRight");
    // Wrapped back to the first tab.
    expect(tabs()[0].getAttribute("aria-selected")).toBe("true");
  });

  it("selects the previous tab with ArrowLeft and wraps at the start", () => {
    render(<ControlledTabs />);
    const list = container.querySelector('[role="tablist"]')!;

    fireKey(list, "ArrowLeft");
    expect(tabs()[2].getAttribute("aria-selected")).toBe("true");
  });

  it("jumps to the first and last tab with Home and End", () => {
    render(<ControlledTabs />);
    const list = container.querySelector('[role="tablist"]')!;

    fireKey(list, "End");
    expect(tabs()[2].getAttribute("aria-selected")).toBe("true");

    fireKey(list, "Home");
    expect(tabs()[0].getAttribute("aria-selected")).toBe("true");
  });

  it("moves DOM focus onto the newly selected tab", () => {
    render(<ControlledTabs />);
    const list = container.querySelector('[role="tablist"]')!;
    tabs()[0].focus();

    fireKey(list, "ArrowRight");
    expect(document.activeElement).toBe(tabs()[1]);
  });

  it("skips disabled tabs during keyboard navigation and blocks their activation", () => {
    const selected: string[] = [];
    const disabledItems: StudioTabItem[] = [
      { id: "one", label: "One" },
      { id: "two", label: "Two", disabled: true },
      { id: "three", label: "Three" }
    ];
    render(<StudioTabs tabs={disabledItems} activeTab="one" onSelect={id => selected.push(id)} ariaLabel="Sections" />);
    const list = container.querySelector('[role="tablist"]')!;

    fireKey(list, "ArrowRight");
    expect(selected).toEqual(["three"]);
    expect(document.activeElement).toBe(tabs()[2]);
    tabs()[1].click();
    expect(selected).toEqual(["three"]);
  });
});

describe("StudioAlert roles", () => {
  it("uses role=alert for urgent tones", () => {
    render(
      <>
        <StudioAlert tone="danger">boom</StudioAlert>
        <StudioAlert tone="warning">careful</StudioAlert>
      </>
    );
    const alerts = container.querySelectorAll('[role="alert"]');
    expect(alerts).toHaveLength(2);
    expect(container.querySelector('.studio-alert[data-tone="danger"]')?.getAttribute("role")).toBe("alert");
    expect(container.querySelector('.studio-alert[data-tone="warning"]')?.getAttribute("role")).toBe("alert");
  });

  it("uses role=status for informational tones", () => {
    render(
      <>
        <StudioAlert tone="info">fyi</StudioAlert>
        <StudioAlert tone="success">done</StudioAlert>
        <StudioAlert>default</StudioAlert>
      </>
    );
    expect(container.querySelectorAll('[role="status"]')).toHaveLength(3);
    expect(container.querySelector('.studio-alert[data-tone="info"]')?.getAttribute("role")).toBe("status");
    expect(container.querySelector('.studio-alert[data-tone="success"]')?.getAttribute("role")).toBe("status");
  });
});

describe("StudioDataGrid semantics", () => {
  const columns = [
    { id: "name", header: "Name", render: (item: { id: string; name: string }) => item.name }
  ];
  const items = [
    { id: "a", name: "Alpha" },
    { id: "b", name: "Beta" }
  ];

  it("uses valid table roles with rows that are not buttons", () => {
    render(<StudioDataGrid columns={columns} items={items} getKey={item => item.id} onSelect={() => {}} selectedKey="a" />);

    expect(container.querySelector('[role="table"]')).not.toBeNull();
    const rows = container.querySelectorAll('.studio-data-grid-row[role="row"]');
    expect(rows).toHaveLength(2);
    rows.forEach(row => expect(row.tagName).not.toBe("BUTTON"));
    expect(container.querySelectorAll('[role="cell"]')).toHaveLength(2);
    // Roving tabindex anchors on the selected row.
    expect((rows[0] as HTMLElement).tabIndex).toBe(0);
    expect((rows[1] as HTMLElement).tabIndex).toBe(-1);
    expect(rows[0].getAttribute("aria-selected")).toBe("true");
  });

  it("activates a row on Enter and Space", () => {
    const selected: string[] = [];
    render(<StudioDataGrid columns={columns} items={items} getKey={item => item.id} onSelect={item => selected.push(item.id)} />);
    const rows = container.querySelectorAll('.studio-data-grid-row[role="row"]');

    fireKey(rows[1], "Enter");
    fireKey(rows[0], " ");
    expect(selected).toEqual(["b", "a"]);
  });

  it("does not let an interactive ancestor outside the row suppress row clicks", () => {
    const selected: string[] = [];
    render(<div role="button"><StudioDataGrid columns={columns} items={items} getKey={item => item.id} onSelect={item => selected.push(item.id)} /></div>);
    flushSync(() => container.querySelector<HTMLElement>('.studio-data-grid-row [role="cell"]')!.click());
    expect(selected).toEqual(["a"]);
  });

  it("renders the emptyState slot when there are no rows", () => {
    render(<StudioDataGrid columns={columns} items={[]} getKey={item => item.id} emptyState={<span>Nothing here</span>} />);
    expect(container.textContent).toContain("Nothing here");
    expect(container.querySelectorAll('.studio-data-grid-row[role="row"]')).toHaveLength(0);
  });
});

it("only renders the shared refresh Slot when the current view contributes it", () => {
  render(<StudioPageHeader title="Editor" actions={<button type="button">Save</button>} />);
  expect(container.querySelector('[data-studio-slot="studio.page-header.refresh"]')).toBeNull();
  render(<StudioPageHeader title="Orders" actions={<button type="button">Create order</button>} actionsLabel="Order actions" refresh={{ id: "orders", label: "Refresh orders", onRefresh() {} }} />);
  const actions = container.querySelector('[role="group"][aria-label="Order actions"]');
  expect(actions?.querySelector('button[aria-label="Refresh orders"]')).not.toBeNull();
  expect(actions?.textContent).toContain("Create order");
  expect(actions?.querySelector('button[aria-haspopup="menu"]')).toBeNull();
});

it("keeps result feedback below an embedded page title in the heading outline", () => {
  render(<><StudioPageHeader title="Embedded collection" headingLevel={2} /><StudioResultState title="Nothing here" headingLevel={3} /></>);
  expect(Array.from(container.querySelectorAll("h1,h2,h3")).map(heading => [heading.tagName, heading.textContent]))
    .toEqual([["H2", "Embedded collection"], ["H3", "Nothing here"]]);
});

it("keeps a string page title in the heading's accessible name and native tooltip", () => {
  render(<StudioPageHeader title="Run · Order fulfillment" headingLevel={2} />);
  const heading = container.querySelector("h2");
  expect(heading?.textContent).toBe("Run · Order fulfillment");
  expect(heading?.getAttribute("title")).toBe("Run · Order fulfillment");
});
