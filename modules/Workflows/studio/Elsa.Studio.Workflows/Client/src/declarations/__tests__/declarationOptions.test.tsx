import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { clearApiCapabilityCache } from "../../shared/capabilities";
import { useDeclarationOptions, type DeclarationOptions } from "../useDeclarationOptions";

let root: Root;
let latest: DeclarationOptions;

afterEach(() => {
  flushSync(() => root.unmount());
  clearApiCapabilityCache();
});

function load(name: string, getJson: (url: string) => Promise<unknown>) {
  const context = { baseUrl: `test://${name}`, http: { getJson } } as never;
  function Host() {
    latest = useDeclarationOptions(context);
    return null;
  }
  root = createRoot(document.createElement("div"));
  flushSync(() => root.render(<Host />));
}

describe("what a declaration can be on this host", () => {
  it("offers the types, and for each type the collections and active storage that fit it", async () => {
    load("options", async url => ({
      "/capabilities": { capabilities: [
        { id: "elsa.api.activity-design", contractVersion: "1", links: [{ rel: "activity-authoring-capabilities", href: "activity-options" }] },
        { id: "elsa.api.expressions", contractVersion: "1", links: [{ rel: "variable-types", href: "expressions/variable-types" }] }
      ] },
      "/expressions/variable-types": { items: [{ alias: "Boolean", displayName: "Boolean", defaultEditor: "checkbox" }] },
      "/activity-options": {
        storageDriverKeys: ["elsa.json", "elsa.number"],
        types: [{ alias: "Boolean", supportsDurability: true, supportedCollectionKinds: ["Single", "List"], compatibleStorageDriverKeys: ["elsa.number", "elsa.inactive"] }]
      }
    }[url]));
    expect(latest.editorFor("Boolean")).toBe("none");
    await vi.waitFor(() => expect(latest.storageStatus).toBe("ready"));
    await vi.waitFor(() => expect(latest.types).toEqual([{ value: "Boolean", label: "Boolean" }]));
    expect(latest.editorFor("Boolean")).toBe("checkbox");
    expect(latest.collectionKindsFor("Boolean")).toEqual(["Single", "List"]);
    expect(latest.storageFor("Boolean").map(storage => storage.value)).toEqual(["elsa.number"]);
  });

  it("lets the author type the alias when the host names no types", async () => {
    load("offline", async () => { throw new Error("offline"); });
    await vi.waitFor(() => expect(latest.storageStatus).toBe("unavailable"));
    expect(latest.types).toBeNull();
    expect(latest.editorFor("Boolean")).toBe("text");
  });
});
