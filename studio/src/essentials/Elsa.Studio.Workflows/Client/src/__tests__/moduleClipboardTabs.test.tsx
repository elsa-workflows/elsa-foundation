import { afterEach, expect, it, vi } from "vitest";
import { testApi } from "./routeRenderingHelpers";
import { register } from "../module";

const tabIdKey = "elsa.studio.activityClipboard.tabId";
afterEach(() => { window.dispatchEvent(new Event("pagehide")); sessionStorage.removeItem(tabIdKey); });

// Studio starts the activity clipboard's tab channel when it registers the module, so a page without the editor still
// answers a duplicated tab's claim (#6404). The tab module also opens its channel when it is evaluated; the test closes
// that channel first, so only register() can open it again.
it("answers a duplicated tab's clipboard claim once registered, on a page without the editor", async () => {
  // A tab that copied activities earlier has a clipboard tab ID; a duplicate of it claims that ID.
  sessionStorage.setItem(tabIdKey, "registered-tab");
  window.dispatchEvent(new Event("pagehide"));
  const probe = new BroadcastChannel("elsa.studio.activityClipboard.tabs");
  (probe as unknown as { unref?: () => void }).unref?.();
  const answers: unknown[] = [];
  probe.onmessage = ({ data }: MessageEvent) => { answers.push(data); };
  try {
    probe.postMessage({ type: "claim", id: "registered-tab", claim: "before-register" });
    await new Promise(resolve => setTimeout(resolve, 50));
    expect(answers, "the closed channel does not answer").not.toContainEqual(expect.objectContaining({ type: "taken" }));
    register(testApi());
    probe.postMessage({ type: "claim", id: "registered-tab", claim: "after-register" });
    await vi.waitFor(() => expect(answers).toContainEqual({ type: "taken", id: "registered-tab", claim: "after-register" }));
  } finally {
    probe.close();
  }
});
