import { useQueryClient } from "@tanstack/react-query";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { expect, it } from "vitest";
import { QueryProvider } from "../app/providers/QueryProvider";
import { authSessionEndedEvent } from "../auth";

it("forgets what one user loaded when their session ends", () => {
  let client!: ReturnType<typeof useQueryClient>;
  const Page = () => { client = useQueryClient(); return null; };
  const root = createRoot(document.createElement("div"));
  flushSync(() => root.render(<QueryProvider><Page /></QueryProvider>));
  client.setQueryData(["tasks"], ["Purchase"]);

  window.dispatchEvent(new Event(authSessionEndedEvent));

  expect(client.getQueryData(["tasks"])).toBeUndefined();
  flushSync(() => root.unmount());
});
