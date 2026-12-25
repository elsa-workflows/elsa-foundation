import React from "react";
import { StatusChip, StudioAlert, StudioButton, StudioPageSection, StudioSectionTable } from "@elsa-workflows/studio-ui";
import { checkForPackages, deleteFeed, type PackageFeed } from "./moduleManagementApi";
import type { PackageActions } from "./PackageFeedsPage";

/** The feeds of a host. Without actions the user can only look. */
export function FeedsSection({ feeds, actions, onEdit, onChanged, restartNeeded }: {
  feeds: PackageFeed[];
  actions?: PackageActions;
  onEdit?(feed: PackageFeed | "new"): void;
  onChanged?(): void;
  restartNeeded?: boolean;
}) {
  const canChange = actions?.canManage && actions.registry.capabilities.canManageFeeds;
  const showsTrust = feeds.some(feed => feed.trust);

  const check = ({ api, run }: PackageActions) => run("Studio could not check for new packages.", async () => {
    const { outcome, failedPackages, isDegraded } = await checkForPackages(api.host.http);
    if (failedPackages.length) return `These packages could not be installed: ${failedPackages.join(", ")}.`;
    if (isDegraded) return "Not every feed or package could be used. Studio's log says why.";
    if (outcome === "Completed") api.notifications?.notify({ level: "success", title: "Studio has the latest packages from its feeds.", message: "Reload Studio to see new modules." });
    else if (outcome === "Accepted") api.notifications?.notify({ level: "info", title: "Studio is checking its feeds for new packages." });
    else return outcome === "Rejected" ? "It is already checking." : "Try again later.";
  });

  const remove = ({ api, run, update, confirm }: PackageActions, feed: PackageFeed) => run(`“${feed.name}” could not be deleted.`, async () => {
    const confirmed = await confirm({
      title: "Delete feed?", message: `Studio gets no more packages from “${feed.name}”. Installed packages stay.`, confirmLabel: "Delete", tone: "danger"
    });
    if (!confirmed) return;
    await deleteFeed(api.host.http, feed.name);
    update({ feeds: feeds.filter(item => item !== feed) });
    api.notifications?.notify({ level: "success", title: `Feed “${feed.name}” deleted.` });
    onChanged?.();
  });

  return <StudioPageSection title="Feeds" actions={actions?.canManage ? <>
    {actions.registry.capabilities.canReconcile && feeds.length ? <StudioButton aria-disabled={actions.busy} onClick={() => { if (!actions.busy) void check(actions); }}>Check for new packages</StudioButton> : null}
    {canChange ? <StudioButton onClick={() => onEdit?.("new")}>New feed</StudioButton> : null}
  </> : null}>
    {restartNeeded ? <StudioAlert tone="info">Restart Studio to use the changed feeds.</StudioAlert> : null}
    {feeds.length ? <StudioSectionTable title="Feeds" items={feeds} getKey={feed => feed.name}
      columns={[
        { id: "name", header: "Name", render: feed => feed.name },
        { id: "address", header: "Address", render: feed => <span className="package-address">{feed.serviceIndex || feed.directoryPath || "—"}</span> },
        { id: "packages", header: "Packages", render: feed => feed.includeAll ? "All" : feed.includePatterns.join(", ") || "None" },
        ...showsTrust ? [{ id: "trust", header: "Trust", render: (feed: PackageFeed) => <StatusChip tone={feed.trust === "Trusted" ? "success" : "warning"}>{feed.trust === "Trusted" ? "Trusted" : "Not trusted"}</StatusChip> }] : []
      ]}
      rowActions={canChange ? {
        getLabel: feed => feed.name,
        getItems: feed => [
          { id: "edit", label: "Edit", onSelect: () => onEdit?.(feed) },
          { id: "delete", label: "Delete", destructive: true, onSelect: () => void remove(actions!, feed) }
        ]
      } : undefined} /> : <p className="package-note">No feeds yet.</p>}
  </StudioPageSection>;
}
