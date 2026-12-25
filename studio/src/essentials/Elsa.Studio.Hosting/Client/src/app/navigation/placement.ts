import {
  defaultStudioNavigationOrder,
  type StudioNavigationContribution,
  type StudioNavigationPlacement,
  type StudioNavigationRequirement
} from "@elsa-workflows/studio-sdk";

export interface NavigationAccess {
  /** Loaded module ids and capabilities. When omitted, `requiresFeature` is not enforced. */
  enabledFeatures?: ReadonlySet<string> | readonly string[];
  roles?: readonly string[];
  permissions?: readonly string[];
  /** Authenticated users are held to role/permission gates; demo/anonymous is not. */
  authenticated?: boolean;
  /**
   * Host-control read (module-management). `admin` items are hidden without it.
   * `settings` items (Appearance) stay visible: they are per-browser, not host-control.
   * Anonymous/demo stays allowed: when sign-in is off the session is never authenticated, the
   * server accepts admin calls anonymously, and `useHostControlAccess` therefore reports
   * `canReadModuleManagement: true`. Only an authenticated user is held to the permission.
   */
  canReadAdmin?: boolean;
}

export function asRequirementList(value: StudioNavigationRequirement | undefined): string[] {
  if (!value) return [];
  return (typeof value === "string" ? [value] : [...value])
    .map(item => item.trim())
    .filter(Boolean);
}

type NavigationPlacementFields = Pick<StudioNavigationContribution, "id" | "placement" | "parentId">;

/** The declared placement, or for a child without one that of its nearest ancestor. */
export function resolveNavigationPlacement(
  item: NavigationPlacementFields,
  navigation: readonly NavigationPlacementFields[] = []
): StudioNavigationPlacement | undefined {
  const visited = new Set<string>();
  let current: NavigationPlacementFields | undefined = item;
  while (current && !visited.has(current.id)) {
    visited.add(current.id);
    if (current.placement) return current.placement;
    const parentId: string | undefined = current.parentId;
    current = parentId ? navigation.find(candidate => candidate.id === parentId) : undefined;
  }
  return undefined;
}

export function getNavigationOrder(item: Pick<StudioNavigationContribution, "order">): number {
  return item.order ?? defaultStudioNavigationOrder;
}

function areFeaturesEnabled(required: StudioNavigationRequirement | undefined, enabled: Iterable<string>) {
  const available = new Set([...enabled].map(normalizeRequirement));
  return asRequirementList(required).every(feature => available.has(normalizeRequirement(feature)));
}

function hasAnyRole(required: StudioNavigationRequirement | undefined, granted: readonly string[] = []) {
  const accepted = asRequirementList(required);
  const available = new Set(granted.map(normalizeRequirement));
  return accepted.length === 0 || accepted.some(role => available.has(normalizeRequirement(role)));
}

function hasAnyPermission(required: StudioNavigationRequirement | undefined, granted: readonly string[] = []): boolean {
  const available = granted.filter(permission => permission === permission.trim())
    .map(permission => normalizeRequirement(permission).normalize("NFC"));
  const accepted = asRequirementList(required);
  return accepted.length === 0 || accepted.some(permission => {
    const key = normalizeRequirement(permission).normalize("NFC");
    if (available.includes(key) || available.includes("*")) return true;

    const [resource, verb, extra] = key.split(":");
    if (!resource || !verb || extra !== undefined) return false;

    // Mirror Foundation identity's resource and verb grants for navigation affordances.
    return available.some(grant => {
      const [grantedResource, grantedVerb, remainder] = grant.split(":");
      if (!grantedResource || !grantedVerb || remainder !== undefined) return false;

      const matchesResource = grantedResource === "*" || grantedResource === resource
        || (grantedResource.endsWith("/*") &&
          (resource === grantedResource.slice(0, -2) || resource.startsWith(grantedResource.slice(0, -1))));
      const matchesVerb = grantedVerb === "*" || grantedVerb === verb || (grantedVerb === "manage" && verb === "read");
      return matchesResource && matchesVerb;
    });
  });
}

/** Pass `navigation` so unset children inherit placement before the admin/settings gate runs. */
export function isNavigationItemAccessible(
  item: StudioNavigationContribution,
  access: NavigationAccess = {},
  navigation: readonly StudioNavigationContribution[] = []
): boolean {
  const placement = resolveNavigationPlacement(item, navigation);
  if (placement === "admin" && access.canReadAdmin === false) {
    return false;
  }

  if (access.enabledFeatures && !areFeaturesEnabled(item.requiresFeature, access.enabledFeatures)) {
    return false;
  }

  if (access.authenticated) {
    if (!hasAnyRole(item.requiresRole, access.roles)) {
      return false;
    }
    if (!hasAnyPermission(item.requiresPermission, access.permissions)) {
      return false;
    }
  }

  return true;
}

/** Gates against the full tree, then drops children whose parent was filtered out. */
export function filterAccessibleNavigation(
  navigation: StudioNavigationContribution[],
  access: NavigationAccess = {}
): StudioNavigationContribution[] {
  const allowed = navigation.filter(item => isNavigationItemAccessible(item, access, navigation));
  const allowedIds = new Set(allowed.map(item => item.id));
  const originalById = new Map(navigation.map(item => [item.id, item]));
  const visible = allowed.filter(item => ancestorsAreAccessible(item, allowedIds, originalById));
  // Group parents link to their first accessible child, never a hidden child's route.
  // Keep the default destination's wider route ownership only while that child remains accessible.
  return visible.flatMap(item => {
    if ((item.childDisplay !== "views" && item.childDisplay !== "links") || item.viewLabel) return [item];
    const first = getChildNavigationItems(visible, item).sort(compareNavigationItems)[0];
    return first ? [{ ...item, path: first.path, activePathPrefix: first.path === item.path ? item.activePathPrefix : undefined }] : [];
  });
}

function ancestorsAreAccessible(
  item: StudioNavigationContribution,
  allowedIds: ReadonlySet<string>,
  originalById: ReadonlyMap<string, StudioNavigationContribution>
): boolean {
  let parentId = item.parentId;
  const seen = new Set<string>();
  while (parentId && originalById.has(parentId) && !seen.has(parentId)) {
    if (!allowedIds.has(parentId)) {
      return false;
    }
    seen.add(parentId);
    parentId = originalById.get(parentId)?.parentId;
  }
  return true;
}

export function getTopLevelNavigationItemsByPlacement(
  navigation: StudioNavigationContribution[],
  placement: StudioNavigationPlacement
) {
  return navigation
    .filter(item => {
      if (resolveNavigationPlacement(item, navigation) !== placement) {
        return false;
      }
      const parent = item.parentId ? navigation.find(candidate => candidate.id === item.parentId) : undefined;
      if (!parent) {
        return true;
      }
      return resolveNavigationPlacement(item, navigation) !== resolveNavigationPlacement(parent, navigation);
    })
    .sort(compareNavigationItems);
}

/** Children that share the parent's resolved placement. Differently placed children are top-level instead. */
export function getChildNavigationItems(
  navigation: readonly StudioNavigationContribution[],
  parent: NavigationPlacementFields
) {
  const parentPlacement = resolveNavigationPlacement(parent, navigation);
  return navigation.filter(item =>
    item.parentId === parent.id && resolveNavigationPlacement(item, navigation) === parentPlacement
  );
}

export function compareNavigationItems(
  a: Pick<StudioNavigationContribution, "id" | "label" | "order">,
  b: Pick<StudioNavigationContribution, "id" | "label" | "order">
) {
  const orderComparison = getNavigationOrder(a) - getNavigationOrder(b);
  if (orderComparison !== 0) {
    return orderComparison;
  }

  return a.label.localeCompare(b.label) || a.id.localeCompare(b.id);
}

function normalizeRequirement(value: string) {
  return value.trim().toLowerCase();
}
