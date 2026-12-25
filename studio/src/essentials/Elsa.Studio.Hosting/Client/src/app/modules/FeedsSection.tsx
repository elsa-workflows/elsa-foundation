import React from "react";
import { OverflowMenu, StatusChip, StudioButton, StudioPageSection, StudioTableContainer } from "@elsa-workflows/studio-ui";
import { checkForPackages, deleteFeed, type PackageFeed } from "./moduleManagementApi";
import type { PackageActions } from "./PackageFeedsPage";

/** The feeds of a host. Without actions the user can only look. */
export function FeedsSection({ feeds, actions, onEdit, onChanged }: {
  feeds: PackageFeed[];
  actions?: PackageActions;
  onEdit?(feed: PackageFeed | "new"): void;
  onChanged?(): void;
}) {
  const canChange = actions?.canManage && actions.registry.capabilities.canManageFeeds;

  const showsTrust = feeds.some(feed => feed.trust);

  const check = ({ api, run }: PackageActions) => run("Studio could not check for new packages.", async () => {
    const { outcome, failedPackages } = await checkForPackages(api.host.http);
    if (outcome === "Completed" && failedPackages.length === 0) api.notifications?.notify({ level: "success", title: "Studio has the latest packages from its feeds." });
    else if (outcome === "Accepted") api.notifications?.notify({ level: "info", title: "Studio is checking its feeds for new packages." });
    else return failedPackages.length ? `These packages could not be installed: ${failedPackages.join(", ")}.` : outcome === "Rejected" ? "It is already checking." : "Try again later.";
  });

  const remove = ({ api, run, confirm }: PackageActions, feed: PackageFeed) => run(`“${feed.name}” could not be deleted.`, async () => {
    const confirmed = await confirm({
      title: "Delete feed?", message: `Studio gets no more packages from “${feed.name}”. Installed packages stay.`, confirmLabel: "Delete", tone: "danger"
    });
    if (!confirmed) return;
    await deleteFeed(api.host.http, feed.name);
    api.notifications?.notify({ level: "success", title: `Feed “${feed.name}” deleted.` });
    onChanged?.();
  });

  return <StudioPageSection title="Feeds" actions={actions?.canManage ? <>
    {actions.registry.capabilities.canReconcile && feeds.length ? <StudioButton aria-disabled={actions.busy} onClick={() => { if (!actions.busy) void check(actions); }}>Check for new packages</StudioButton> : null}
    {canChange ? <StudioButton onClick={() => onEdit?.("new")}>New feed</StudioButton> : null}
  </> : null}>
    {feeds.length ? <StudioTableContainer role="region" aria-label="Feeds table" tabIndex={0}>
      <table className="studio-table">
        <thead><tr><th scope="col">Name</th><th scope="col">Address</th><th scope="col" className="package-feed-filter">Packages</th>{showsTrust ? <th scope="col">Trust</th> : null}{canChange ? <th scope="col">Actions</th> : null}</tr></thead>
        <tbody>{feeds.map(feed => <tr key={feed.name}>
          <td>{feed.name}</td>
          <td>{feed.serviceIndex || feed.directoryPath || "—"}</td>
          <td className="package-feed-filter">{feed.includeAll ? "All" : feed.includePatterns.join(", ") || "None"}</td>
          {showsTrust ? <td><StatusChip tone={feed.trust === "Trusted" ? "success" : "warning"}>{feed.trust === "Trusted" ? "Trusted" : "Not trusted"}</StatusChip></td> : null}
          {canChange ? <td><OverflowMenu ariaLabel={`Actions for ${feed.name}`} items={[
            { id: "edit", label: "Edit", onSelect: () => onEdit?.(feed) },
            { id: "delete", label: "Delete", destructive: true, onSelect: () => void remove(actions!, feed) }
          ]} /></td> : null}
        </tr>)}</tbody>
      </table>
    </StudioTableContainer> : <p className="package-note">No feeds yet.</p>}
  </StudioPageSection>;
}
