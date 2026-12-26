import { useCallback, useEffect, useRef, useState } from "react";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { message, targets, type TaskTargets } from "./taskApi";

const noTargets: TaskTargets = { users: [], groups: [], moreUsers: false, moreGroups: false };

/** Reads the people and groups that can hold a task, one page at a time. After a failure, `loadMore` asks for the same page again. */
export function useTaskTargets(api: ElsaStudioModuleApi) {
  const [available, setAvailable] = useState(noTargets);
  const [error, setError] = useState("");
  const [skip, setSkip] = useState(0);
  const [loading, setLoading] = useState(false);
  const busy = useRef(false);
  const requestScope = useRef<{ active: boolean }>({ active: false });

  const load = useCallback(async (offset: number) => {
    const scope = requestScope.current;
    if (busy.current || !scope.active) return;
    busy.current = true;
    setLoading(true);
    try {
      const page = await targets(api, offset);
      if (!scope.active) return;
      setAvailable(previous => ({
        ...page,
        users: mergeTargets(previous.users, page.users),
        groups: mergeTargets(previous.groups, page.groups)
      }));
      setSkip(offset + 100);
      setError("");
    } catch (failure) {
      if (scope.active) setError(message(failure));
    } finally {
      if (scope.active) {
        busy.current = false;
        setLoading(false);
      }
    }
  }, [api]);

  useEffect(() => {
    const scope = { active: true };
    requestScope.current = scope;
    busy.current = false;
    setAvailable(noTargets);
    setSkip(0);
    void load(0);
    return () => { scope.active = false; };
  }, [load]);

  return { ...available, error, loading, loadMore: () => void load(skip) };
}

function mergeTargets<T extends { id: string }>(current: T[], next: T[]) {
  return [...new Map([...current, ...next].map(item => [item.id, item])).values()];
}
