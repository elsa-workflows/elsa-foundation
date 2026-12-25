import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { ActivationStrategySection } from "../ActivationStrategySection";
import { updateActivationStrategy } from "../../workflow-model/workflowProperties";
import { clearApiCapabilityCache } from "../../shared/capabilities";

const strategies = [
  { alias: "Singleton", displayName: "Singleton", description: "One run of this workflow.", requiresCorrelationId: false },
  { alias: "Acme.Customer", displayName: "One per customer", description: "One run per customer.", requiresCorrelationId: true }
];

let container: HTMLDivElement;
let root: ReturnType<typeof createRoot>;
beforeEach(() => { container = document.createElement("div"); root = createRoot(container); });
afterEach(() => { flushSync(() => root.unmount()); clearApiCapabilityCache(); });

async function render(strategyOptions: unknown, { advertised = true, list = async () => ({ items: strategies }) } = {}) {
  const getJson = vi.fn(async (path: string) => path === "/capabilities" ? {
    capabilities: [{ id: "elsa.api.runtime", contractVersion: "1", links: advertised
      ? [{ rel: "runtime-activation-strategies", href: "custom/strategies" }] : [] }]
  } : list());
  const context = { baseUrl: `test://${Math.random()}`, http: { getJson } } as unknown as StudioEndpointContext;
  const onChange = vi.fn();
  flushSync(() => root.render(<ActivationStrategySection context={context} strategyOptions={strategyOptions} onChange={onChange} />));
  expect(container.querySelector("[role='status']")!.textContent).toContain("Loading activation strategies");
  await vi.waitFor(() => expect(container.textContent).not.toContain("Loading"));
  return {
    select: container.querySelector<HTMLSelectElement>("select")!,
    help: () => container.querySelector("#wf-activation-strategy-help")!.textContent,
    getJson,
    onChange
  };
}

const labels = (select: HTMLSelectElement) => [...select.options].map(option => option.textContent);

function choose(select: HTMLSelectElement, value: string) {
  select.value = value;
  flushSync(() => select.dispatchEvent(new Event("change", { bubbles: true })));
}

describe("activation strategy", () => {
  beforeEach(() => document.body.append(container));
  afterEach(() => container.remove());

  it("offers the strategies of the host and reports the chosen alias", async () => {
    const { select, help, getJson, onChange } = await render({});
    expect(labels(select)).toEqual(["Always start", "Singleton", "One per customer"]);
    expect(getJson).toHaveBeenCalledWith("/custom/strategies");
    expect(help()).toContain("Every start creates a run");
    choose(select, "Acme.Customer");
    expect(onChange).toHaveBeenCalledWith("Acme.Customer");
  });

  it("says when every start needs a correlation id", async () => {
    const { help } = await render({ activationStrategyType: "Acme.Customer" });
    expect(help()).toContain("One run per customer. Every start needs a correlation id");
  });

  it("goes back to starting always", async () => {
    const { select, onChange } = await render({ activationStrategyType: "Singleton" });
    choose(select, "");
    expect(onChange).toHaveBeenCalledWith(null);
  });

  it("keeps a stored strategy that the host does not have", async () => {
    const { select, help, onChange } = await render({ activationStrategyType: "Acme.Gone" });
    expect(labels(select)).toContain("Acme.Gone (not on this host)");
    expect(select.value).toBe("Acme.Gone");
    expect(help()).toContain("publishing will reject it");
    expect(onChange).not.toHaveBeenCalled();
  });

  it("shows the stored strategy when the host does not list its strategies", async () => {
    await render({ activationStrategyType: "Singleton" }, { advertised: false });
    expect(container.querySelector("output")!.textContent).toBe("Singleton");
    expect(container.querySelector("[role='status']")!.textContent).toContain("not available from this host");
  });

  it("says that loading failed, also without a stored strategy, and tries again", async () => {
    const list = vi.fn(async () => ({ items: strategies })).mockRejectedValueOnce(new Error("offline"));
    await render({}, { list });
    expect(container.querySelector("output")!.textContent).toBe("Always start");
    const alert = container.querySelector("[role='alert']")!;
    expect(alert.textContent).toContain("Activation strategies could not be loaded");
    flushSync(() => alert.querySelector("button")!.click());
    await vi.waitFor(() => expect(labels(container.querySelector("select")!)).toContain("Singleton"));
  });

  it("changes only its own option", () => {
    const options = { futureOption: 1, activationStrategyType: "Singleton" };
    expect(updateActivationStrategy(options, "Correlation")).toEqual({ futureOption: 1, activationStrategyType: "Correlation" });
    expect(updateActivationStrategy(options, null)).toEqual({ futureOption: 1 });
  });
});
