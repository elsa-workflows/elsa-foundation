import { useEffect, useState } from "react";
import { useStudioRouteLocation } from "@elsa-workflows/studio-sdk";

/** What each list, by its path, was last searched for. */
const searches = new Map<string, string>();

const readSearch = (address: URL) => address.searchParams.get("search") ?? "";

function withSearch(href: string, search: string): string {
  const address = new URL(href, window.location.href);
  if (search) address.searchParams.set("search", search); else address.searchParams.delete("search");
  return `${address.pathname}${address.search}${address.hash}`;
}

/** Leads back to a list as the user left it. Other addresses stay the same. */
export function withLastSearch(href: string): string {
  const search = searches.get(new URL(href, window.location.href).pathname);
  return search ? withSearch(href, search) : href;
}

/**
 * The search of a list, kept in its address. A user who comes back to the list with Back or a breadcrumb finds the same
 * search; the menu opens the whole list.
 */
export function useStudioListSearch(): [search: string, setSearch: (search: string) => void] {
  const address = useStudioRouteLocation();
  const [search, setSearch] = useState(() => readSearch(address));
  useEffect(() => {
    const follow = () => setSearch(readSearch(new URL(window.location.href)));
    window.addEventListener("popstate", follow);
    return () => window.removeEventListener("popstate", follow);
  }, []);
  useEffect(() => {
    if (search) searches.set(address.pathname, search); else searches.delete(address.pathname);
  }, [address.pathname, search]);
  return [search, next => {
    setSearch(next);
    window.history.replaceState(window.history.state, "", withSearch(window.location.href, next));
  }];
}
