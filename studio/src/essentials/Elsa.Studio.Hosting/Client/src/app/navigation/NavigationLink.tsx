import React from "react";
import { isStudioWorkspaceTabClick, openStudioWorkspaceTab, qualifyStudioBackendPath } from "@elsa-workflows/studio-sdk";

export interface NavigationLinkProps extends Omit<React.ComponentPropsWithoutRef<"a">, "href" | "onClick"> {
  path: string;
  current?: boolean;
  onNavigate(path: string): void;
}

/** A Studio link that keeps the browser's own new-tab clicks and Studio's workspace-tab click. */
export function NavigationLink({ path, current, onNavigate, ...props }: NavigationLinkProps) {
  return <a aria-current={current ? "page" : undefined} {...props} href={qualifyStudioBackendPath(path)} onClick={event => {
    if (isStudioWorkspaceTabClick(event) && openStudioWorkspaceTab(path)) {
      event.preventDefault();
      return;
    }
    if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    onNavigate(path);
  }} />;
}
