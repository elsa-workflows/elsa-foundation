import { useState } from "react";

/** The tabs that the user has opened. Their content is mounted then, and kept while another tab is open. */
export function useVisited(active: string | undefined): ReadonlySet<string | undefined> {
  const [visited, setVisited] = useState<ReadonlySet<string | undefined>>(new Set([active]));
  if (!visited.has(active)) setVisited(new Set([...visited, active]));
  return visited;
}
