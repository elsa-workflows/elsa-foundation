import React from "react";
import type { StudioAssistantContextAttachment } from "@elsa-workflows/studio-sdk";

export function AssistantContextChips({ attachments }: { attachments: StudioAssistantContextAttachment[] }) {
  if (attachments.length === 0) {
    return null;
  }

  return (
    <div className="assistant-context-chips" aria-label="Assistant context">
      {attachments.map(attachment => (
        <span key={attachment.id} className="assistant-context-chip" data-sensitivity={attachment.sensitivity}>
          <span>{attachment.label}</span>
          {contextMetadata(attachment) ? <small>{contextMetadata(attachment)}</small> : null}
          {attachment.sensitivity === "secret-redacted" ? <em>redacted</em> : null}
        </span>
      ))}
    </div>
  );
}

function contextMetadata(attachment: StudioAssistantContextAttachment) {
  // Only backend-admitted envelope metadata is shared presentation. The owning module interprets
  // resource payloads and may include an appropriate display name in its declared label.
  const origin = attachment.origin ? {
    clientSnapshot: "Client snapshot",
    resourceData: "Resource data",
    authoritativeRead: "Authoritative read",
    installedGuidance: "Installed guidance"
  }[attachment.origin] : undefined;
  const target = attachment.target;
  const resource = target ? [target.resourceType, target.resourceId].filter(Boolean).join(" ") : undefined;
  return [attachment.moduleId ?? attachment.source, origin, resource, target?.revision ? `Revision ${target.revision}` : undefined].filter(Boolean).join(" · ");
}
