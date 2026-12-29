import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { StudioBreadcrumbs } from "../../layout/Breadcrumbs";
import { useStudioListSearch } from "../useStudioListSearch";

let setSearch: (search: string) => void;
function List() {
  const [search, set] = useStudioListSearch();
  setSearch = set;
  return <output>{search}</output>;
}

describe("useStudioListSearch", () => {
  const host = document.createElement("div");
  let root: ReturnType<typeof createRoot>;
  const show = (page: React.ReactElement) => flushSync(() => root.render(page));
  const go = (path: string) => flushSync(() => {
    window.history.pushState(null, "", path);
    window.dispatchEvent(new PopStateEvent("popstate"));
  });
  const breadcrumb = () => host.querySelector("a")!.getAttribute("href");
  beforeEach(() => { root = createRoot(host); });
  afterEach(() => flushSync(() => root.unmount()));

  it("keeps the search in the address, next to what else is there", () => {
    window.history.replaceState({ kept: true }, "", "/services?host=server");
    show(<List />);
    flushSync(() => setSearch("R & D"));
    expect(host.textContent).toBe("R & D");
    expect(window.location.search).toBe("?host=server&search=R+%26+D");
    expect(window.history.state).toEqual({ kept: true });
    flushSync(() => setSearch(""));
    expect(window.location.search).toBe("?host=server");
  });

  it("returns to the search through a breadcrumb, until the list is opened without one", () => {
    const detail = <StudioBreadcrumbs items={[{ href: "/services?host=server", label: "Services" }]} current="Mail" />;
    window.history.replaceState(null, "", "/services");
    show(<List />);
    flushSync(() => setSearch("mail"));
    window.history.pushState(null, "", "/services/mail");
    show(detail);
    expect(breadcrumb()).toBe("/services?host=server&search=mail");

    window.history.pushState(null, "", breadcrumb());
    show(<List />);
    expect(host.textContent).toBe("mail");
    go("/services");
    expect(host.textContent).toBe("");
    show(detail);
    expect(breadcrumb()).toBe("/services?host=server");
  });
});
