import React from "react";
import { isStudioWorkspaceTabClick, openStudioWorkspaceTab, qualifyStudioBackendPath } from "@elsa-workflows/studio-sdk";
import { navigateStudioPath } from "./homeData";

export function HomeLink({ href, ...rest }: { href: string } & Omit<React.ComponentPropsWithoutRef<"a">, "href" | "onClick">) {
  const targetHref = qualifyStudioBackendPath(href);
  return <a {...rest} href={targetHref} onClick={event => {
    if (isStudioWorkspaceTabClick(event) && openStudioWorkspaceTab(href)) {
      event.preventDefault();
      return;
    }
    if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    navigateStudioPath(targetHref);
  }} />;
}
