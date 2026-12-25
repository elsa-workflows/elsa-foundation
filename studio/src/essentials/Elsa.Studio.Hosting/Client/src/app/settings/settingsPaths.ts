import type { StudioNavigationContribution } from "@elsa-workflows/studio-sdk";

const settingsPathPrefix = "/settings";

export function settingsPathFor(item: Pick<StudioNavigationContribution, "id">) {
  return `${settingsPathPrefix}/${item.id}`;
}

export function isSettingsRootPath(path: string) {
  return path === settingsPathPrefix;
}

export function isSettingsDeepLinkPath(path: string) {
  return path === settingsPathPrefix || path.startsWith(`${settingsPathPrefix}/`);
}
