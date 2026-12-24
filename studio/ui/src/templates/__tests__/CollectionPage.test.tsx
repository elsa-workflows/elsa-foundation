import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioCollectionPage, type StudioCollectionPageProps } from "../CollectionPage";

interface Secret { id: string; name: string; status: string }
const secrets: Secret[] = [{ id: "1", name: "smtp", status: "Active" }, { id: "2", name: "stripe", status: "Expired" }];

let unmount: (() => void) | null = null;
afterEach(() => { unmount?.(); unmount = null; });

function render(props: Partial<StudioCollectionPageProps<Secret>>) {
  const host = document.body.appendChild(document.createElement("div"));
  const root = createRoot(host);
  unmount = () => { flushSync(() => root.unmount()); host.remove(); };
  flushSync(() => root.render(<StudioCollectionPage<Secret> title="Secrets" resource={{ singular: "secret", plural: "secrets" }}
    items={[]} getKey={secret => secret.id} loading={false} onRefresh={() => {}}
    empty={{ icon: null, description: "Store a password once." }}
    columns={[{ id: "name", header: "Name", render: secret => secret.name }, { id: "status", header: "Status", kind: "status", render: secret => secret.status }]}
    {...props} />));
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

  it("says when the server returned only the first items", () => {
    expect(render({ items: secrets, truncated: true, search: { value: "s", onChange() {} } }).textContent)
      .toContain("First 2 secrets. Search to find others.");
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
});
