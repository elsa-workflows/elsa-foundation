import { expect, it, vi } from "vitest";

it("gives vi.waitFor more than its default second in this suite", async () => {
  const ready = Date.now() + 1_200;
  await vi.waitFor(() => expect(Date.now()).toBeGreaterThanOrEqual(ready));
});

it("still lets a call choose its own timeout", async () => {
  await expect(vi.waitFor(() => expect(false).toBe(true), { timeout: 100 })).rejects.toThrow();
});
