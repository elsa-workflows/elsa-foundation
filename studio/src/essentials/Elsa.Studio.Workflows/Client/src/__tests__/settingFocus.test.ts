import { afterEach, describe, expect, it } from "vitest";
import { keepSettingFocus } from "../settingFocus";

const fast = { tickMs: 1, settleTicks: 3, attempts: 40 };
const make = (tag: string, label: string) => { const element = document.createElement(tag); element.setAttribute("aria-label", label); if (tag !== "button") element.tabIndex = -1; document.body.append(element); return element; };

describe("keepSettingFocus", () => {
  afterEach(() => { document.body.innerHTML = ""; });

  it("retries while focus stays on the trigger until the target can take it", async () => {
    const trigger = make("button", "trigger");
    const target = make("section", "target");
    trigger.focus();
    let refusals = 3;
    const focus = HTMLElement.prototype.focus;
    target.focus = function () { if (refusals-- > 0) return; focus.call(this); };
    await expect(keepSettingFocus(target, () => target, trigger, () => true, fast)).resolves.toBe(true);
    expect(document.activeElement).toBe(target);
  });

  it("focuses the replacement when the focused target is replaced", async () => {
    const trigger = make("button", "trigger");
    let current = make("section", "first");
    current.focus();
    setTimeout(() => { current.remove(); current = make("section", "replacement"); }, 2);
    await expect(keepSettingFocus(current, () => current, trigger, () => true, { ...fast, settleTicks: 8 })).resolves.toBe(true);
    expect(document.activeElement?.getAttribute("aria-label")).toBe("replacement");
  });

  it("stops when the user moves focus to another control", async () => {
    const trigger = make("button", "trigger");
    const target = make("section", "target");
    const other = make("button", "other");
    target.focus();
    setTimeout(() => other.focus(), 1);
    await expect(keepSettingFocus(target, () => target, trigger, () => true, { ...fast, settleTicks: 20 })).resolves.toBe(true);
    expect(document.activeElement).toBe(other);
  });

  it("does not pull focus back after a blank click while the target is still connected", async () => {
    const trigger = make("button", "trigger");
    const target = make("section", "target");
    target.focus();
    setTimeout(() => target.blur(), 1);
    await expect(keepSettingFocus(target, () => target, trigger, () => true, { ...fast, settleTicks: 20 })).resolves.toBe(true);
    expect(document.activeElement).toBe(document.body);
  });

  it("reports false when focus never lands within its attempts", async () => {
    const trigger = make("button", "trigger");
    const target = make("section", "target");
    trigger.focus();
    target.focus = () => undefined;
    await expect(keepSettingFocus(target, () => target, trigger, () => true, fast)).resolves.toBe(false);
    expect(document.activeElement).toBe(trigger);
  });

  it("reports false when the user moves before focus lands", async () => {
    const trigger = make("button", "trigger");
    const target = make("section", "target");
    const other = make("button", "other");
    trigger.focus();
    target.focus = () => undefined;
    setTimeout(() => other.focus(), 1);
    await expect(keepSettingFocus(target, () => target, trigger, () => true, fast)).resolves.toBe(false);
    expect(document.activeElement).toBe(other);
  });

  it("reports false once the request is superseded", async () => {
    const trigger = make("button", "trigger");
    const target = make("section", "target");
    trigger.focus();
    target.focus = () => undefined;
    let current = true;
    setTimeout(() => { current = false; }, 3);
    await expect(keepSettingFocus(target, () => target, trigger, () => current, { ...fast, attempts: 1000 })).resolves.toBe(false);
  });
});
