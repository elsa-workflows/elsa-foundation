import React, { useRef, useState } from "react";
import { CloudUpload } from "lucide-react";
import { OverflowMenu, StudioButton, StudioPageSection, StudioTableContainer, StudioTimestamp } from "@elsa-workflows/studio-ui";
import { deleteUpload, describeFailure, uploadPackage, type UploadedPackage } from "./moduleManagementApi";
import type { PackageActions } from "./PackageFeedsPage";

/** The package files a user put on the host, next to those that come from its feeds. Without actions the user can only look. */
export function UploadedPackagesSection({ uploads, actions }: { uploads: UploadedPackage[]; actions?: PackageActions }) {
  const canUpload = actions?.canManage && actions.registry.capabilities.canUploadPackages;

  const remove = ({ api, run, confirm }: PackageActions, fileName: string) => run(`“${fileName}” could not be deleted.`, async () => {
    const confirmed = await confirm({
      title: "Delete uploaded package?", message: `Studio deletes “${fileName}” and stops using the modules in it.`, confirmLabel: "Delete", tone: "danger"
    });
    if (!confirmed) return;
    await deleteUpload(api.host.http, fileName);
    api.notifications?.notify({ level: "success", title: `“${fileName}” deleted.` });
  });

  return <StudioPageSection title="Uploaded packages" description={canUpload ? "Studio installs a package shortly after you upload it." : undefined}>
    {canUpload ? <PackageDropZone actions={actions!} /> : null}
    {uploads.length ? <StudioTableContainer role="region" aria-label="Uploaded packages table" tabIndex={0}>
      <table className="studio-table">
        <thead><tr><th scope="col">File</th><th scope="col">Size</th><th scope="col">Uploaded</th>{canUpload ? <th scope="col">Actions</th> : null}</tr></thead>
        <tbody>{uploads.map(file => <tr key={file.fileName}>
          <td>{file.fileName}</td>
          <td>{formatSize(file.size)}</td>
          <td><StudioTimestamp value={file.lastWriteTimeUtc} /></td>
          {canUpload ? <td><OverflowMenu ariaLabel={`Actions for ${file.fileName}`} items={[{ id: "delete", label: "Delete", destructive: true, onSelect: () => void remove(actions!, file.fileName) }]} /></td> : null}
        </tr>)}</tbody>
      </table>
    </StudioTableContainer> : <p className="package-note">No uploaded packages.</p>}
  </StudioPageSection>;
}

function PackageDropZone({ actions: { api, run, busy } }: { actions: PackageActions }) {
  const inputRef = useRef<HTMLInputElement>(null);
  const [dragging, setDragging] = useState(false);

  const upload = (files: File[]) => run(files.length === 1 ? `“${files[0].name}” could not be uploaded.` : "Not every package was uploaded.", async () => {
    if (!files.every(file => file.name.toLowerCase().endsWith(".nupkg"))) return "Choose .nupkg files only.";
    const answers = await Promise.allSettled(files.map(file => uploadPackage(api.host.http, file)));
    const failures = answers.flatMap((answer, index) => answer.status === "rejected" ? [{ name: files[index].name, reason: describeFailure(answer.reason) }] : []);
    const uploaded = files.length - failures.length;
    if (uploaded) api.notifications?.notify({ level: "success", title: uploaded === 1 ? "1 package uploaded." : `${uploaded} packages uploaded.` });
    if (failures.length) return files.length === 1 ? failures[0].reason : failures.map(failure => `${failure.name}: ${failure.reason}`).join(" ");
  });

  return <div className="package-drop-zone" data-dragging={dragging || undefined}
    onDragOver={event => { event.preventDefault(); if (!busy) setDragging(true); }}
    onDragLeave={event => { if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setDragging(false); }}
    onDrop={event => {
      event.preventDefault();
      setDragging(false);
      if (!busy && event.dataTransfer.files.length) void upload([...event.dataTransfer.files]);
    }}>
    <span>Drop .nupkg files here, or choose them.</span>
    <StudioButton aria-disabled={busy} onClick={() => { if (!busy) inputRef.current?.click(); }}><CloudUpload size={16} aria-hidden="true" />Upload packages</StudioButton>
    <input ref={inputRef} type="file" accept=".nupkg" multiple hidden aria-label="Package files" onChange={event => {
      const files = [...event.target.files ?? []];
      // So that choosing the same file again counts as a change.
      event.target.value = "";
      if (files.length) void upload(files);
    }} />
  </div>;
}

function formatSize(bytes: number) {
  if (bytes < 1024) return `${bytes} B`;
  return bytes < 1024 * 1024 ? `${(bytes / 1024).toFixed(1)} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}
