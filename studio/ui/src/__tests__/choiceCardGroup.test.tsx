import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioChoiceCardGroup, type StudioChoiceCardOption } from "../forms/ChoiceCardGroup";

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

describe("StudioChoiceCardGroup", () => {
  const options: StudioChoiceCardOption<"flowchart" | "sequence" | "state-machine">[] = [
    { value: "flowchart", title: "Flowchart", description: "Visual branches and loops" },
    { value: "sequence", title: "Sequence", description: "Linear step-by-step", disabled: true },
    { value: "state-machine", title: "State machine", description: "Event-driven transitions" }
  ];

  it("exposes radiogroup semantics, roving tabindex, and arrow/Home/End keyboard selection skipping disabled options", () => {
    function Harness() {
      const [value, setValue] = React.useState<"flowchart" | "sequence" | "state-machine">("flowchart");
      return (
        <StudioChoiceCardGroup
          label="Root activity"
          value={value}
          options={options}
          onChange={setValue}
          columns={2}
        />
      );
    }

    const host = mount(<Harness />);
    const group = host.querySelector<HTMLElement>('[role="radiogroup"]')!;
    expect(group.getAttribute("aria-label")).toBe("Root activity");
    expect(group.getAttribute("data-columns")).toBe("2");

    const radios = [...group.querySelectorAll<HTMLButtonElement>('[role="radio"]')];
    expect(radios).toHaveLength(3);
    expect(radios[0].getAttribute("aria-checked")).toBe("true");
    expect(radios[0].tabIndex).toBe(0);
    expect(radios[1].disabled).toBe(true);
    expect(radios[1].tabIndex).toBe(-1);
    expect(radios[2].getAttribute("aria-checked")).toBe("false");
    expect(radios[2].tabIndex).toBe(-1);

    radios[0].focus();
    flushSync(() => radios[0].dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true })));
    expect(document.activeElement).toBe(radios[2]);
    expect(radios[2].getAttribute("aria-checked")).toBe("true");
    expect(radios[0].getAttribute("aria-checked")).toBe("false");

    flushSync(() => radios[2].dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft", bubbles: true })));
    expect(document.activeElement).toBe(radios[0]);
    expect(radios[0].getAttribute("aria-checked")).toBe("true");

    flushSync(() => radios[0].dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true })));
    expect(document.activeElement).toBe(radios[2]);
    expect(radios[2].getAttribute("aria-checked")).toBe("true");

    flushSync(() => radios[2].dispatchEvent(new KeyboardEvent("keydown", { key: "Home", bubbles: true })));
    expect(document.activeElement).toBe(radios[0]);
    expect(radios[0].getAttribute("aria-checked")).toBe("true");
  });

  it("renders optional previews and icons and notifies onClick", () => {
    const onChange = vi.fn();
    const host = mount(
      <StudioChoiceCardGroup
        label="Theme mode"
        value="light"
        columns={4}
        onChange={onChange}
        options={[
          { value: "light", title: "Light", preview: <div data-testid="preview-light" /> },
          { value: "dark", title: "Dark", icon: <span data-testid="icon-dark" /> }
        ]}
      />
    );

    expect(host.querySelector('[data-testid="preview-light"]')).not.toBeNull();
    expect(host.querySelector('[data-testid="icon-dark"]')).not.toBeNull();

    const radios = [...host.querySelectorAll<HTMLButtonElement>('[role="radio"]')];
    flushSync(() => radios[1].click());
    expect(onChange).toHaveBeenCalledWith("dark");
  });
});
