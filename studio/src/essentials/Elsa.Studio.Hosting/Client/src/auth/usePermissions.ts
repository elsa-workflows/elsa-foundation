import { useMemo } from "react";
import { hasEffectivePermission } from "./hasEffectivePermission";
import { useAuthSession } from "./useAuthSession";
import type { PermissionSet } from "./types";

export function usePermissions(): PermissionSet {
  const { permissions } = useAuthSession();

  return useMemo(() => {
    const has = (key: string) => hasEffectivePermission(permissions, key);
    return { has, hasAny: keys => keys.some(has), hasAll: keys => keys.every(has) };
  }, [permissions]);
}
