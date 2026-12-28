import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { StudioBreadcrumbs } from "../../layout/Breadcrumbs";
import { StudioCollectionPage, type StudioCollectionPageProps } from "../CollectionPage";

interface Secret { id: string; name: string; status: string }
const secrets: Secret[] = [{ id: "1", name: "smtp", status: "Active" }, { id: "2", name: "stripe", status: "Expired" }];

let unmount: (() => void) | null = null;
let update: (props: Partial<StudioCollectionPageProps<Secret>>) => void;
afterEach(() => { unmount?.(); unmount = null; window.history.replaceState(null, "", "/"); });

function render(props: Partial<StudioCollectionPageProps<Secret>>) {
  const host = document.body.appendChild(document.createElement("div"));
  const root = createRoot(host);
  unmount = () => { flushSync(() => root.unmount()); host.remove(); };
  update = next => render({ ...props, ...next });
  const render = (props: Partial<StudioCollectionPageProps<Secret>>) => flushSync(() => root.render(<StudioCollectionPage<Secret> title="Secrets" resource={{ singular: "secret", plural: "secrets" }}
    items={[]} getKey={secret => secret.id} loading={false} onRefresh={() => {}}
    empty={{ icon: null, description: "Store a password once." }}
    columns={[{ id: "name", header: "Name", render: secret => secret.name }, { id: "status", header: "Status", kind: "status", render: secret => secret.status }]}
    {...props} />));
  render(props);
  return host;
}
const buttons = (host: HTMLElement, name: string) => [...host.querySelectorAll("button")].filter(button => button.textContent === name);

describe("StudioCollectionPage", () => {
  it("opens an item from its row and counts the items", () => {
    const onOpen = vi.fn();
    const host = render({ items: secrets, onOpen });
    host.querySelectorAll<HTMLElement>("tbody tr")[1].click();
    expect(onOpen).toHaveBeenCalledWith(secrets[1]);
    expect(host.textContent).toContain("2 secrets");
  });

  it("takes the focus that the page before it lost", () => {
    const host = render({});
    expect(document.activeElement).toBe(host.querySelector("section"));
  });

  describe("a return to the list", () => {
    const visit = (props: Partial<StudioCollectionPageProps<Secret>> = {}) => { unmount?.(); return render({ items: secrets, onOpen() {}, ...props }); };
    const row = (host: HTMLElement) => host.querySelectorAll<HTMLElement>("tbody tr")[1];
    const page = (host: HTMLElement) => host.querySelector("section");
    /** Leaves the list for the opened item, whose breadcrumb leads back through a new history entry. */
    const clickBreadcrumb = (onClick: () => void) => {
      unmount?.();
      const host = document.body.appendChild(document.createElement("div"));
      const root = createRoot(host);
      flushSync(() => root.render(<StudioBreadcrumbs items={[{ label: "Secrets", onClick }]} />));
      host.querySelector("button")!.click();
      flushSync(() => root.unmount());
      host.remove();
    };
    beforeEach(() => {
      window.history.replaceState({ host: "tab" }, "", "/secrets");
      row(visit()).click();
    });

    it("continues at the opened item on Back, once the items are there", () => {
      expect(window.history.state).toMatchObject({ host: "tab" });
      const host = visit({ items: [], loading: true });
      expect(document.activeElement).toBe(page(host));
      update({ items: secrets, loading: false });
      expect(document.activeElement).toBe(row(host));
    });

    it("continues at the opened item on Back while the focus is still on another part of Studio, unless it moves", () => {
      const menu = document.body.appendChild(document.createElement("button"));
      const other = document.body.appendChild(document.createElement("button"));
      unmount?.();
      menu.focus();
      const host = visit();
      expect(document.activeElement).toBe(row(host));

      unmount?.();
      menu.focus();
      visit({ items: [], loading: true });
      other.focus();
      update({ items: secrets, loading: false });
      expect(document.activeElement).toBe(other);
      menu.remove();
      other.remove();
    });

    it("continues at the opened item through a breadcrumb, also after Back and Forward and past a page that shows an empty list first", () => {
      visit();
      clickBreadcrumb(() => window.history.pushState(null, "", "/secrets"));
      visit({ items: [], loading: true });
      const host = visit();
      expect(document.activeElement).toBe(row(host));
    });

    it("starts at the top on an ordinary visit", () => {
      window.history.pushState(null, "", "/secrets");
      const host = visit();
      expect(document.activeElement).toBe(page(host));
    });

    it.each([
      ["leads to another page", () => window.history.pushState(null, "", "/feeds")],
      ["was cancelled", () => {}]
    ])("starts at the top on an ordinary visit after a breadcrumb that %s", (_, onClick) => {
      window.history.pushState(null, "", "/secrets/item");
      clickBreadcrumb(onClick);
      window.history.pushState(null, "", "/secrets");
      const host = visit();
      expect(document.activeElement).toBe(page(host));
    });

    it("continues at an item that a link in its row opened", () => {
      const columns = [{ id: "name", header: "Name", render: (secret: Secret) => <a href="/secrets/item" onClick={event => event.preventDefault()}>{secret.name}</a> }];
      window.history.pushState(null, "", "/secrets");
      visit({ columns }).querySelectorAll<HTMLElement>("tbody a")[1].click();
      const host = visit({ columns });
      expect(document.activeElement).toBe(row(host));
    });
  });

  it("clears the search and every filter when they match nothing", () => {
    const search = { value: "s", onChange: vi.fn() };
    const status = { label: "Status", value: "Revoked", options: [{ value: "Revoked", label: "Revoked" }], onChange: vi.fn() };
    const host = render({ search, filters: [status] });
    expect(host.textContent).toContain("No secrets match your filters");
    host.querySelector<HTMLButtonElement>(".studio-collection-empty button")!.click();
    expect(search.onChange).toHaveBeenCalledWith("");
    expect(status.onChange).toHaveBeenCalledWith("");
  });

  it("preserves search when clearing filters from the active chips bar and restores focus cleanly", () => {
    function StatefulCollection({ includeSearch = true }: { includeSearch?: boolean }) {
      const [searchValue, setSearchValue] = React.useState("stripe");
      const [statusValue, setStatusValue] = React.useState("Active");
      const [ownerValue, setOwnerValue] = React.useState("ann");
      return (
        <StudioCollectionPage<Secret>
          title="Secrets"
          resource={{ singular: "secret", plural: "secrets" }}
          items={secrets}
          getKey={secret => secret.id}
          loading={false}
          onRefresh={() => {}}
          empty={{ icon: null, description: "Store a password once." }}
          columns={[{ id: "name", header: "Name", render: secret => secret.name }]}
          search={includeSearch ? { value: searchValue, onChange: setSearchValue } : undefined}
          filters={[
            { label: "Status", value: statusValue, options: [{ value: "Active", label: "Active" }], onChange: setStatusValue },
            { label: "Owner", value: ownerValue, input: "text", advanced: true, onChange: setOwnerValue }
          ]}
        />
      );
    }

    const host = document.body.appendChild(document.createElement("div"));
    const root = createRoot(host);
    unmount = () => { flushSync(() => root.unmount()); host.remove(); };
    flushSync(() => root.render(<StatefulCollection includeSearch />));

    const clearFiltersButton = host.querySelector<HTMLButtonElement>(".studio-active-filters-clear")!;
    clearFiltersButton.focus();
    flushSync(() => clearFiltersButton.click());
    expect(host.querySelector(".studio-active-filters")).toBeNull();
    expect(host.querySelector<HTMLInputElement>("input[type=search]")!.value).toBe("stripe");
    expect(document.activeElement).toBe(host.querySelector("input[type=search]"));

    // Without search, removing the last chip via keyboard restores focus to the Filters trigger.
    flushSync(() => root.render(<StatefulCollection key="no-search" includeSearch={false} />));
    const removeStatus = host.querySelector<HTMLButtonElement>('button[aria-label="Remove Status: Active"]')!;
    removeStatus.focus();
    flushSync(() => removeStatus.dispatchEvent(new KeyboardEvent("keydown", { key: "Backspace", bubbles: true })));
    const removeOwner = host.querySelector<HTMLButtonElement>('button[aria-label="Remove Owner: ann"]')!;
    expect(document.activeElement).toBe(removeOwner);

    flushSync(() => removeOwner.dispatchEvent(new KeyboardEvent("keydown", { key: "Delete", bubbles: true })));
    expect(host.querySelector(".studio-active-filters")).toBeNull();
    expect(document.activeElement).toBe(host.querySelector(".studio-collection-filters-trigger"));
  });

  it("names each row's menu after its item and keeps it apart from opening the item", () => {
    const onOpen = vi.fn();
    const host = render({ items: secrets, onOpen, rowActions: { getLabel: secret => secret.name, getItems: () => [{ id: "test", label: "Test", onSelect() {} }] } });
    host.querySelector<HTMLElement>("[aria-label='Actions for stripe']")!.click();
    expect(onOpen).not.toHaveBeenCalled();
  });

  it("has a menu only on rows with actions, and no column for them when no row has any", () => {
    const actionsOf = (...names: string[]) => ({ getLabel: (secret: Secret) => secret.name, getItems: (secret: Secret) => names.includes(secret.name) ? [{ id: "test", label: "Test", onSelect() {} }] : [] });
    const host = render({ items: secrets, rowActions: actionsOf("smtp") });
    expect([...host.querySelectorAll("button[aria-label^='Actions for']")].map(item => item.getAttribute("aria-label"))).toEqual(["Actions for smtp"]);
    expect(host.querySelectorAll("[data-kind=actions]")).toHaveLength(3);
    update({ rowActions: actionsOf() });
    expect(host.querySelectorAll("[data-kind=actions]")).toHaveLength(0);
  });

  it("lists the optional columns in a menu, and leaves out those the user didn't choose", () => {
    const onChange = vi.fn();
    const host = render({ items: secrets, columns: [
      { id: "name", header: "Name", render: secret => secret.name },
      { id: "owner", header: "Owner", optional: { shown: false, onChange }, render: () => "Finance" },
      { id: "status", header: "Status", optional: { shown: true, onChange: () => {} }, render: secret => secret.status }
    ] });
    expect([...host.querySelectorAll("th")].map(header => header.textContent)).toEqual(["Name", "Status"]);
    flushSync(() => buttons(host, "Columns")[0].click());
    const items = [...document.querySelectorAll<HTMLElement>('[role="menuitemcheckbox"]')];
    expect(items.map(item => [item.textContent, item.ariaChecked ?? item.getAttribute("aria-checked")])).toEqual([["Owner", "false"], ["Status", "true"]]);
    items[0].click();
    expect(onChange).toHaveBeenCalledWith(true);
  });

  it("says when the server returned only the first items", () => {
    expect(render({ items: secrets, truncated: true, search: { value: "s", onChange() {} } }).textContent)
      .toContain("First 2 secrets. Search to find others.");
  });

  it("counts against the total until every part is loaded, and moves on to the first new row", () => {
    const onLoadMore = vi.fn();
    const host = render({ items: secrets, onOpen() {}, paging: { totalCount: 3, onLoadMore } });
    expect(host.querySelector("footer")?.textContent).toContain("2 of 3 secrets");
    buttons(host, "Load more")[0].focus();
    buttons(host, "Load more")[0].click();
    expect(onLoadMore).toHaveBeenCalledOnce();
    update({ paging: { totalCount: 3, onLoadMore, loadingMore: true } });
    update({ items: [...secrets, { id: "3", name: "s3", status: "Active" }], paging: { totalCount: 3 } });
    expect(host.querySelector("footer")?.textContent).toBe("3 secrets");
    expect(document.activeElement).toBe(host.querySelectorAll("tbody tr")[2]);
  });

  it("moves on to the first new row when the page had it already", () => {
    const host = render({ items: secrets.slice(0, 1), onOpen() {}, paging: { totalCount: 2, onLoadMore() {} } });
    buttons(host, "Load more")[0].focus();
    buttons(host, "Load more")[0].click();
    update({ items: secrets, paging: { totalCount: 2 } });
    expect(document.activeElement).toBe(host.querySelectorAll("tbody tr")[1]);
  });

  it("leaves the focus on Load more when the new rows don't take it", () => {
    const paging = { totalCount: 9, onLoadMore() {} };
    const host = render({ items: secrets, paging });
    const loadMore = buttons(host, "Load more")[0];
    loadMore.focus();
    loadMore.click();
    update({ paging: { ...paging, loadingMore: true } });
    update({ items: [...secrets, { id: "3", name: "s3", status: "Active" }] });
    expect(document.activeElement).toBe(loadMore);
  });

  it("switches views and tells an empty view from an empty list", () => {
    const onChange = vi.fn();
    const views = { value: "all", options: [{ id: "all", label: "All" }, { id: "expired", label: "Expired" }], onChange };
    const host = render({ views });
    expect(host.textContent).toContain("No secrets yet");
    buttons(host, "Expired")[0].click();
    expect(onChange).toHaveBeenCalledWith("expired");
    update({ views: { ...views, value: "expired" } });
    expect(host.textContent).toContain("No secrets in this viewChoose another view");
    update({ views: { ...views, value: "expired", options: [views.options[0], { ...views.options[1], empty: "Every secret is valid." }] } });
    expect(host.textContent).toContain("No secrets in this viewEvery secret is valid.");
  });

  it("links the chosen view to its results", () => {
    const views = { value: "all", options: [{ id: "all", label: "All" }, { id: "expired", label: "Expired" }], onChange: vi.fn() };
    const host = render({ views });
    const linked = () => {
      const tab = host.querySelector('[role="tab"][aria-selected="true"]')!;
      const panel = host.querySelector('[role="tabpanel"]')!;
      return tab.getAttribute("aria-controls") === panel.id && panel.getAttribute("aria-labelledby") === tab.id;
    };
    expect(linked()).toBe(true);
    update({ views: { ...views, value: "expired" } });
    expect(linked()).toBe(true);
  });

  it("names the results after the page when the current view is not offered", () => {
    const host = render({ views: { value: "deleted", options: [{ id: "all", label: "All" }], onChange: vi.fn() } });
    const results = host.querySelector("[role=group][tabindex='-1']")!;
    expect(document.getElementById(results.getAttribute("aria-labelledby")!)?.textContent).toBe("Secrets");
  });

  it("lets the keyboard scroll a table whose rows don't open", () => {
    const host = render({ items: secrets });
    const table = () => host.querySelector('[role="region"][aria-label="Secrets table"]');
    expect(table()?.getAttribute("tabindex")).toBe("0");
    update({ onOpen: vi.fn() });
    expect(table()).toBeNull();
  });

  it("names the chosen part on the button of the panel, and closes the panel after a choice", () => {
    const aside = { label: "Folders", value: "All", content: (close: () => void) => <button onClick={close}>Finance</button> };
    const host = render({ aside });
    const toggle = () => host.querySelector("aside button")!;
    flushSync(() => (toggle() as HTMLElement).click());
    expect(toggle().getAttribute("aria-expanded")).toBe("true");
    flushSync(() => buttons(host, "Finance")[0].click());
    expect(document.activeElement).toBe(toggle());
    update({ aside: { ...aside, value: "Finance" } });
    expect(toggle().textContent).toBe("Folders: Finance");
    expect(toggle().getAttribute("aria-expanded")).toBe("false");
  });

  it("tells how many items are loaded when the server doesn't tell the total", () => {
    const host = render({ items: secrets, paging: { onLoadMore() {} } });
    expect(host.querySelector("footer")?.textContent).toBe("2 secrets loadedLoad more");
    update({ paging: {} });
    expect(host.querySelector("footer")?.textContent).toBe("2 secrets");
  });

  it("moves focus to Try again when loading more fails, also when the browser left it on the button", () => {
    const paging = { onLoadMore() {} };
    const host = render({ items: secrets, paging });
    const loadMore = buttons(host, "Load more")[0];
    loadMore.focus();
    loadMore.click();
    update({ items: secrets, paging: { ...paging, loadingMore: true } });
    update({ items: secrets, paging, error: "The server is not reachable." });
    expect(document.activeElement).toBe(buttons(host, "Try again")[0]);
  });

  it("scrolls to a notice when it appears", () => {
    const scrolled = vi.fn();
    HTMLElement.prototype.scrollIntoView = scrolled;
    render({ items: secrets });
    expect(scrolled).not.toHaveBeenCalled();
    update({ notice: "smtp could not be deleted." });
    expect(scrolled).toHaveBeenCalledOnce();
  });

  it("keeps focus in the page when an action removes or disables the row or button that had it, and leaves it alone otherwise", () => {
    const host = render({ items: secrets, onOpen() {} });
    const results = host.querySelector("[role=group][tabindex='-1']");
    update({ items: secrets.slice(1) });
    expect(document.activeElement).toBe(host.querySelector("section"));
    update({ items: secrets });

    const selection = { selected: new Set(["2"]), onChange() {}, getLabel: (secret: Secret) => secret.name, actions: () => null };
    update({ selection });
    buttons(host, "Clear selection")[0].focus();
    update({ selection: { ...selection, selected: new Set() } });
    expect(document.activeElement).toBe(results);

    host.querySelector<HTMLElement>("tbody tr")!.focus();
    update({ items: secrets.slice(1) });
    expect(document.activeElement).toBe(results);

    update({ selection: { ...selection, actions: () => <button>Delete</button> } });
    buttons(host, "Delete")[0].focus();
    update({ selection: { ...selection, actions: () => <button disabled>Delete</button> } });
    expect(document.activeElement).toBe(results);
  });

  it("applies a typed filter on Enter or on leaving the field, and shows a value that changed elsewhere", () => {
    const owner = { label: "Owner", value: "", input: "text" as const, advanced: true, onChange: vi.fn() };
    const host = render({ items: secrets, filters: [owner] });
    expect(host.querySelector(".studio-collection-advanced-panel")).toBeNull();
    flushSync(() => buttons(host, "Filters")[0].click());
    const input = host.querySelector("input")!;
    expect(input.labels![0].textContent).toBe("Owner");
    const type = (value: string) => flushSync(() => {
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, value);
      input.dispatchEvent(new Event("input", { bubbles: true }));
    });
    type(" ann ");
    expect(owner.onChange).not.toHaveBeenCalled();
    input.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
    expect(owner.onChange).toHaveBeenLastCalledWith("ann");
    update({ filters: [{ ...owner, value: "ann" }] });
    expect(input.value).toBe("ann");
    expect(host.querySelector<HTMLButtonElement>(".studio-collection-filters-trigger")?.getAttribute("aria-label")).toBe("Filters (1)");
    type("bob");
    input.dispatchEvent(new FocusEvent("focusout", { bubbles: true }));
    expect(owner.onChange).toHaveBeenLastCalledWith("bob");
  });

  it("selects one or all items that the actions apply to, without opening them", () => {
    const onOpen = vi.fn();
    const onChange = vi.fn();
    const items = [...secrets, { id: "3", name: "locked", status: "Active" }];
    const selection = { selected: new Set<string>(), onChange, getLabel: (secret: Secret) => secret.name, canSelect: (secret: Secret) => secret.name !== "locked", actions: () => <button>Delete</button> };
    const host = render({ items, onOpen, selection });
    const box = (name: string) => host.querySelector<HTMLInputElement>(`input[aria-label="${name}"]`);
    expect(buttons(host, "Delete")).toHaveLength(0);
    expect(box("Select locked")).toBeNull();
    box("Select stripe")!.click();
    expect(onChange).toHaveBeenLastCalledWith(new Set(["2"]));
    expect(onOpen).not.toHaveBeenCalled();
    box("Select all loaded items")!.click();
    expect(onChange).toHaveBeenLastCalledWith(new Set(["1", "2"]));

    update({ selection: { ...selection, selected: new Set(["2"]) } });
    expect(host.textContent).toContain("1 secret selected");
    expect(buttons(host, "Delete")).toHaveLength(1);
    expect(box("Select all loaded items")!.indeterminate).toBe(true);

    update({ items: items.slice(0, 1), selection: { ...selection, selected: new Set(["2"]) } });
    expect(buttons(host, "Delete")).toHaveLength(0);
  });

  it("keeps focus in the page when Try again disappears, unless the user moved on", () => {
    const search = { value: "", onChange() {} };
    const host = render({ search, error: "The server is not reachable." });
    const retry = () => { buttons(host, "Try again")[0].focus(); buttons(host, "Try again")[0].click(); update({ loading: true, error: null }); };
    retry();
    update({ error: "Still not reachable." });
    expect(document.activeElement).toBe(buttons(host, "Try again")[0]);
    retry();
    host.querySelector("input")!.focus();
    update({ error: "Still not reachable." });
    expect(document.activeElement).toBe(host.querySelector("input"));
    retry();
    update({ items: secrets, error: null });
    expect(document.activeElement?.querySelector("table")).not.toBeNull();
  });

  it("keeps the title, search and columns while the first load runs", () => {
    const host = render({ loading: true, search: { value: "", onChange() {} } });
    expect(host.querySelector("[role=status]")?.textContent).toBe("Loading secrets");
    expect(host.querySelector("h2")?.textContent).toBe("Secrets");
    expect(host.querySelector("input[type=search]")).not.toBeNull();
    expect([...host.querySelectorAll("th")].map(header => header.textContent)).toEqual(["Name", "Status"]);
    expect(host.textContent).not.toContain("No secrets yet");
  });

  it("repeats the primary action when there is nothing yet", () => {
    const onCreate = vi.fn();
    const host = render({ create: { onCreate } });
    expect(host.textContent).toContain("No secrets yet");
    buttons(host, "New secret")[1].click();
    expect(onCreate).toHaveBeenCalledOnce();
  });

  it("offers to clear a search without matches", () => {
    const onChange = vi.fn();
    const host = render({ search: { value: "missing", onChange } });
    expect(host.textContent).toContain("No secrets match your search");
    buttons(host, "Clear search")[0].click();
    expect(onChange).toHaveBeenCalledWith("");
    expect(document.activeElement).toBe(host.querySelector("input[type=search]"));
  });

  it.each([["without items", []], ["with items from an earlier load", secrets]])("reports a failed load once %s", (_, items) => {
    const onRefresh = vi.fn();
    const host = render({ items, error: "The server is not reachable.", onRefresh });
    expect(host.textContent!.split("Secrets could not be loaded")).toHaveLength(2);
    expect(host.querySelectorAll("[role=alert]")).toHaveLength(1);
    expect(host.querySelectorAll("tbody tr")).toHaveLength(items.length);
    buttons(host, "Try again")[0].click();
    expect(onRefresh).toHaveBeenCalledOnce();
  });

  it("renders inline breadcrumbs, secondaryActions, and manageItems to the left of the primary CTA", () => {
    const onManageTags = vi.fn();
    const host = render({
      items: secrets,
      breadcrumbs: <StudioBreadcrumbs items={[{ label: "Library", href: "/library" }]} current="Secrets" />,
      secondaryActions: <button type="button">Import</button>,
      manageItems: [{ id: "tags", label: "Manage tags", onSelect: onManageTags }],
      create: { onCreate: vi.fn() }
    });

    expect(host.querySelector(".studio-page-header-copy > nav[aria-label='Breadcrumb']")).not.toBeNull();
    const actionButtons = [...host.querySelectorAll<HTMLButtonElement>(".studio-page-actions button")].map(button => button.textContent || button.getAttribute("aria-label"));
    expect(actionButtons.slice(-3)).toEqual(["Import", "Manage", "New secret"]);

    const manageButton = host.querySelector<HTMLButtonElement>('button[aria-label="Manage"]')!;
    flushSync(() => manageButton.click());
    const menuItem = document.querySelector<HTMLButtonElement>('[role="menuitem"]')!;
    expect(menuItem.textContent).toBe("Manage tags");
    flushSync(() => menuItem.click());
    expect(onManageTags).toHaveBeenCalledOnce();
  });

  it("splits toolbarEnd to the trailing side, renders active filter chips automatically, and hides single-option empty filters", () => {
    const onStatusChange = vi.fn();
    const onCustomRemove = vi.fn();
    const host = render({
      items: secrets,
      search: { value: "", onChange: vi.fn() },
      filters: [
        { label: "Status", value: "Active", options: [{ value: "Active", label: "Active" }, { value: "Expired", label: "Expired" }], onChange: onStatusChange },
        { label: "Scope", value: "", options: [], onChange: vi.fn() }
      ],
      toolbarEnd: <button type="button">Views</button>,
      activeChips: [{ id: "tag:prod", label: "Tag: prod", onRemove: onCustomRemove }]
    });

    expect(host.querySelector(".studio-collection-toolbar-start")).not.toBeNull();
    expect(host.querySelector(".studio-collection-toolbar-end button")?.textContent).toBe("Views");
    expect(host.querySelectorAll("select")).toHaveLength(1);

    const chips = [...host.querySelectorAll(".studio-active-filter-chip-label")].map(el => el.textContent);
    expect(chips).toEqual(["Status: Active", "Tag: prod"]);

    flushSync(() => host.querySelector<HTMLButtonElement>('button[aria-label="Remove Status: Active"]')!.click());
    expect(onStatusChange).toHaveBeenCalledWith("");

    flushSync(() => host.querySelector<HTMLButtonElement>('button[aria-label="Remove Tag: prod"]')!.click());
    expect(onCustomRemove).toHaveBeenCalledOnce();
  });

  it("does not auto-derive chips for opaque control filters and relies on explicit activeChips instead", () => {
    const host = render({
      items: secrets,
      filters: [
        { label: "Workflow", value: "def-guid-123", onChange: vi.fn(), control: <button type="button">Workflow picker</button> },
        { label: "Saved view", value: "view-guid-456", onChange: vi.fn(), control: <button type="button">Views</button> },
        { label: "Tags", value: "set", advanced: true, onChange: vi.fn(), control: <button type="button">Tag rules</button> }
      ]
    });

    expect(host.querySelector(".studio-active-filters")).toBeNull();

    update({
      activeChips: [{ id: "workflow", label: "Workflow: Order intake", onRemove: vi.fn() }]
    });
    const chips = [...host.querySelectorAll(".studio-active-filter-chip-label")].map(el => el.textContent);
    expect(chips).toEqual(["Workflow: Order intake"]);
  });

  it("supports controlled advancedOpen/onAdvancedOpenChange and auto-opens uncontrolled advanced filters that arrive pre-populated", () => {
    const onAdvancedOpenChange = vi.fn();
    const owner = { label: "Owner", value: "", input: "text" as const, advanced: true, onChange: vi.fn() };
    const host = render({
      items: secrets,
      filters: [owner],
      advancedOpen: false,
      onAdvancedOpenChange
    });

    const trigger = host.querySelector<HTMLButtonElement>(".studio-collection-filters-trigger")!;
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(host.querySelector(".studio-collection-advanced-panel")).toBeNull();

    flushSync(() => trigger.click());
    expect(onAdvancedOpenChange).toHaveBeenLastCalledWith(true);
    // Controlled prop remains false until the parent updates it.
    expect(host.querySelector(".studio-collection-advanced-panel")).toBeNull();

    update({ advancedOpen: true, onAdvancedOpenChange });
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(host.querySelector(".studio-collection-advanced-panel")).not.toBeNull();

    flushSync(() => trigger.click());
    expect(onAdvancedOpenChange).toHaveBeenLastCalledWith(false);

    // Uncontrolled mode: when advanced filters arrive later already populated, the panel auto-opens.
    unmount?.();
    const lateHost = render({ items: secrets, filters: [] });
    expect(lateHost.querySelector(".studio-collection-advanced-panel")).toBeNull();
    update({ filters: [{ label: "Owner", value: "ann", input: "text", advanced: true, onChange: vi.fn() }] });
    expect(lateHost.querySelector(".studio-collection-advanced-panel")).not.toBeNull();
    expect(lateHost.querySelector<HTMLButtonElement>(".studio-collection-filters-trigger")?.getAttribute("aria-expanded")).toBe("true");
  });

  it("hides pagination footer on 0-item collections and preserves horizontal scroll cues on wide tables", () => {
    const host = render({ items: [], paging: { totalCount: 0 } });
    expect(host.querySelector("footer.studio-collection-footer")).toBeNull();

    update({ items: secrets, paging: { totalCount: 2 } });
    expect(host.querySelector("footer.studio-collection-footer")).not.toBeNull();

    const container = host.querySelector<HTMLElement>(".studio-table-container.studio-collection-results")!;
    Object.defineProperty(container, "scrollWidth", { configurable: true, value: 900 });
    Object.defineProperty(container, "clientWidth", { configurable: true, value: 320 });
    Object.defineProperty(container, "scrollLeft", { configurable: true, value: 40 });
    flushSync(() => container.dispatchEvent(new Event("scroll")));
    expect(container.dataset.scrollStart).toBe("true");
    expect(container.dataset.scrollEnd).toBe("true");
  });

  it("supports custom footer (auto-hidden when empty), errorState, getRowLabel/getRowTitle and empty.actions", () => {
    const onOpen = vi.fn();
    const host = render({
      items: [],
      empty: {
        icon: null,
        title: "No secrets",
        description: "Add your first secret.",
        actions: <button type="button">Import secrets</button>
      },
      footer: <footer className="custom-footer">Custom pagination</footer>
    });
    expect(host.querySelector(".custom-footer")).toBeNull();
    expect(buttons(host, "Import secrets")).toHaveLength(1);

    update({
      items: secrets,
      onOpen,
      getRowLabel: secret => `Open secret ${secret.name}`,
      getRowTitle: secret => `Secret ${secret.name} (${secret.status})`,
      footer: <footer className="custom-footer">Custom pagination</footer>
    });
    expect(host.querySelector(".custom-footer")?.textContent).toBe("Custom pagination");
    const firstRow = host.querySelector<HTMLTableRowElement>("tbody tr")!;
    expect(firstRow.getAttribute("aria-label")).toBe("Open secret smtp");
    expect(firstRow.getAttribute("title")).toBe("Secret smtp (Active)");

    const onRetry = vi.fn();
    update({
      items: [],
      errorState: { title: "Custom failure", description: "Connection lost", onRetry, retryLabel: "Reconnect" }
    });
    expect(host.querySelector("[role='alert']")?.textContent).toContain("Custom failure");
    flushSync(() => buttons(host, "Reconnect")[0].click());
    expect(onRetry).toHaveBeenCalledOnce();
  });
});
