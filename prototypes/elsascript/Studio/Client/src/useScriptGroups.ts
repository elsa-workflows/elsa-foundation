import { useMemo, useState } from "react";
import type { Step } from "./module";

export function useScriptGroups(activities?: Record<string, Step>) {
  const [expanded, setExpanded] = useState<Set<string>>(() => new Set());
  return useMemo(
    () => ({
      activities,
      expanded,
      toggle(key: string) {
        setExpanded((previous) => {
          const next = new Set(previous);
          if (!next.delete(key)) next.add(key);
          return next;
        });
      },
    }),
    [activities, expanded],
  );
}
