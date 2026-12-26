import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { PublicationReviewDialog } from "../../editor/WorkflowEditor";
import { activationSlotReadsUnavailableReason, type PublicationIntent } from "../publishingApi";
import {
  createPublicationReview,
  publicationBlockedMessage,
  type PublicationReviewState,
  type PublicationVersionSelection
} from "../publicationReview";
import type { ActivityCatalogItem, WorkflowDraft } from "../../workflow-model/workflowTypes";
import {
  foreignSlotOwner,
  importedActivationSlot,
  publicationPreflight,
  publishedSlot,
  versionDetails,
  withoutPublication
} from "../../__tests__/fixtures/publicationSlots";

let mounted: { root: ReturnType<typeof createRoot>; container: HTMLDivElement } | null = null;

afterEach(() => {
  if (!mounted) return;
  flushSync(() => mounted!.root.unmount());
  mounted.container.remove();
  mounted = null;
});

describe("publication channel UX", () => {
  it("starts with the proposed version and compact change summary, with all three disclosures collapsed", () => {
    const container = render(review({
      proposedVersion: "2.0.0",
      preflight: preflight({
        triggers: [{ change: "added", key: "http:orders", cardinality: "exclusive" }]
      })
    }));
    expect(container.querySelector("h3")?.textContent).toBe("Publish workflow");
    expect(container.querySelector(".wf-publication-header p")?.textContent).toBe("Update the published workflow with your latest changes.");
    expect(container.querySelectorAll(".wf-publication-body > .studio-disclosure-fold")).toHaveLength(3);
    const options = summary(container, "Publishing options")!.parentElement!;
    const changes = summary(container, "Review changes")!.parentElement!;
    const technical = summary(container, "Technical details")!.parentElement!;
    expect(options.dataset.open).toBe("false");
    expect(changes.dataset.open).toBe("false");
    expect(technical.dataset.open).toBe("false");
    expect(container.querySelector("select[aria-label='Publication channel']")?.closest(".studio-disclosure-fold")).toBe(options);
    expect(container.querySelector(".wf-publication-baseline")?.closest(".studio-disclosure-fold")).toBe(changes);
    expect(text(container)).toContain("Version 2.0.0");
    expect(container.querySelector(".wf-publication-change-summary")?.textContent).toBe("Changes: 1 activity · 1 trigger");
    expect(container.querySelector("#publication-review-status")?.getAttribute("data-visible")).toBe("false");
    expect(button(container, "Cancel").getAttribute("data-variant")).toBe("default");
    expect(button(container, "Publish").getAttribute("data-variant")).toBe("primary");
    expect(button(container, "Publish").disabled).toBe(false);
    expect(text(container)).not.toContain("captured editor state");
  });

  it("uses occupancy when an authoritative preflight is not available", () => {
    const container = render(review({ slots: [], preflight: undefined }));

    expect(container.querySelector(".wf-publication-header p")?.textContent).toBe("Make your latest changes available to run.");
  });

  it("keeps technical evidence in its own collapsed top-level disclosure", () => {
    const container = render(review({
      preflight: preflight({
        policyRevision: 7,
        claims: [{ key: "http:orders", cardinality: "exclusive" }]
      })
    }));

    const changes = summary(container, "Review changes")!.parentElement!;
    const technical = summary(container, "Technical details")!.parentElement!;
    expect(technical.dataset.open).toBe("false");
    expect(technical.parentElement?.closest(".studio-disclosure-fold")).toBeNull();
    expect(technical.textContent).toContain("Policy");
    expect(technical.textContent).toContain("host · revision 7");
    expect(technical.textContent).toContain("http:orders (exclusive)");
    expect(changes.textContent).not.toContain("http:orders");
  });

  it("shows grouped conflict counts while publication identifiers stay in Technical details", () => {
    const triggerKey = "sha256:8a80851546a1f1875cf5c1d78dbbc51ac6e42d8f8f47b3f77b6e5db34f01c3cb";
    const publicationId = "publication-7f4d2a1c-9b6e-4f20-a45d-01a28dbe3381";
    const container = render(review({
      proposedVersion: "2.0.0",
      preflight: preflight({
        canActivate: false,
        claims: [{ key: triggerKey, cardinality: "exclusive" }],
        triggers: [{ change: "added", key: triggerKey, cardinality: "exclusive" }],
        conflicts: [
          { key: triggerKey, cardinality: "exclusive", publicationId, slotName: "default" },
          { key: triggerKey, cardinality: "exclusive", publicationId: `${publicationId}-other`, slotName: "default" }
        ]
      })
    }));

    const changes = summary(container, "Review changes")!.parentElement!;
    const technical = summary(container, "Technical details")!.parentElement!;
    const conflictAlert = container.querySelector<HTMLElement>(".wf-publication-risks[role='alert']")!;
    expect(conflictAlert.textContent).toContain("1 trigger conflicts with channel default.");
    expect(conflictAlert.textContent).toContain("Trigger conflict");
    expect(conflictAlert.querySelector(".wf-publication-selection")?.textContent).toBe(triggerKey);
    expect(conflictAlert.textContent).not.toContain(publicationId);
    expect(container.querySelector(".wf-publication-change-summary")?.textContent).toBe("Changes: 1 activity · 1 trigger");
    expect(changes.textContent).toContain("1 added");
    expect(changes.textContent).not.toContain(triggerKey);
    expect(changes.textContent).not.toContain(publicationId);
    expect(technical.dataset.open).toBe("false");
    expect(technical.textContent).toContain(triggerKey);
    expect(technical.textContent).toContain(publicationId);
  });

  it("shows a conflict descriptor as the primary label and the raw key as muted detail", () => {
    const triggerKey = "httpendpoint:sha256:2b7c93605ce7dee2b58db62d6b0da54c6c7d7945ba83baecc93938e897a797bc";
    const container = render(review({
      preflight: preflight({
        canActivate: false,
        conflicts: [{
          key: triggerKey,
          cardinality: "exclusive",
          publicationId: "publication-9",
          slotName: "default",
          descriptor: "GET /orders/{id}"
        }]
      })
    }));

    const conflictAlert = container.querySelector<HTMLElement>(".wf-publication-risks[role='alert']")!;
    expect(conflictAlert.textContent).toContain("1 trigger conflicts with channel default.");
    expect(conflictAlert.textContent).toContain("GET /orders/{id}");
    expect(conflictAlert.querySelector(".wf-publication-selection")?.textContent).toBe(triggerKey);
    expect(conflictAlert.textContent).not.toContain("publication-9");
  });

  it("shows a generic primary label and the raw key as muted detail when no descriptor is present", () => {
    const triggerKey = "httpendpoint:sha256:2b7c93605ce7dee2b58db62d6b0da54c6c7d7945ba83baecc93938e897a797bc";
    const container = render(review({
      preflight: preflight({
        canActivate: false,
        conflicts: [{
          key: triggerKey,
          cardinality: "exclusive",
          publicationId: "publication-9",
          slotName: "default"
        }]
      })
    }));

    const conflictAlert = container.querySelector<HTMLElement>(".wf-publication-risks[role='alert']")!;
    expect(conflictAlert.textContent).toContain("Trigger conflict");
    expect(conflictAlert.querySelector(".wf-publication-selection")?.textContent).toBe(triggerKey);
    expect(conflictAlert.textContent).not.toContain("GET /orders/{id}");
  });

  it.each([
    ["missing", undefined],
    ["stale", publicationPreflight({ slotName: "blue" })]
  ] as const)("does not present local trigger differences as authoritative when preflight is %s", (_state, preflightValue) => {
    const container = render(reviewWithLocalTrigger({ preflight: preflightValue }));
    const summaryLines = [...container.querySelectorAll<HTMLElement>(".wf-publication-change-summary")]
      .map(line => line.textContent);
    const changes = summary(container, "Review changes")!.parentElement!;
    const triggerRow = [...changes.querySelectorAll("dt")].find(term => term.textContent === "Triggers");

    expect(summaryLines).toEqual(["Changes: 1 activity", "Trigger changes have not been checked."]);
    expect(triggerRow?.nextElementSibling?.textContent).toBe("Not checked");
  });

  it("shows matching-preflight trigger counts when the target has no comparable design baseline", () => {
    const container = render(reviewWithLocalTrigger({
      policy: { defaultAction: "replace", defaultSlotName: "imported", source: "host" },
      slots: [withoutPublication(importedActivationSlot())],
      intent: { action: "replace", slotName: "imported" },
      preflight: publicationPreflight({
        slotName: "imported",
        triggers: [{ change: "added", key: "http:orders", cardinality: "exclusive" }]
      })
    }));
    const summaryLines = [...container.querySelectorAll<HTMLElement>(".wf-publication-change-summary")]
      .map(line => line.textContent);

    expect(summaryLines).toContain("Trigger changes: 1 added");
    expect(summaryLines[0]).toContain("Not compared: imported is occupied by an activation from artifact-reconciliation (orders-bundle)");
  });

  it("does not count retained-only preflight triggers as changes", () => {
    const container = render(reviewWithLocalTrigger({
      preflight: publicationPreflight({
        triggers: [{ change: "retained", key: "http:orders", cardinality: "exclusive" }]
      })
    }));
    const compactSummary = container.querySelector<HTMLElement>(".wf-publication-change-summary")!;
    const changes = summary(container, "Review changes")!.parentElement!;
    const triggerRow = [...changes.querySelectorAll("dt")].find(term => term.textContent === "Triggers");

    expect(compactSummary.textContent).toBe("Changes: 1 activity");
    expect(triggerRow?.nextElementSibling?.textContent).toBe("1 retained");
  });

  it("lists existing channels and exposes a distinct create-new path", () => {
    const onReview = vi.fn(async () => undefined);
    const container = render(review({ slots: [occupiedBlue()] }), { onReview });
    const select = container.querySelector<HTMLSelectElement>("select[aria-label='Publication channel']")!;

    expect([...select.options].map(option => option.textContent)).toEqual([
      "default (normal)",
      "blue",
      "Create new channel…"
    ]);

    changeSelect(select, "__create-publication-channel__");

    expect(container.querySelector("input[aria-label='New publication channel']")).not.toBeNull();
    expect(text(container)).toContain("Enter a channel name before publishing.");
    expect(button(container, "Publish").disabled).toBe(true);
  });

  it("derives replacement for an occupied named channel and preserves its concurrency guard", () => {
    const onReview = vi.fn(async () => undefined);
    const container = render(review({ slots: [occupiedBlue()] }), { onReview });
    const select = container.querySelector<HTMLSelectElement>("select[aria-label='Publication channel']")!;

    changeSelect(select, "blue");

    expect(container.querySelector(".wf-publication-header p")?.textContent).toBe("Update the published workflow in blue.");
    expect(button(container, "Publish").disabled).toBe(true);
    expect(onReview).toHaveBeenCalledWith(
      expect.anything(),
      { action: "replace", slotName: "blue", expectedPublicationId: "publication-blue" },
      { mode: "automatic" });
  });

  it("shows the fetched design version's label in the baseline when one was fetched for the slot", () => {
    const onReview = vi.fn(async () => undefined);
    const container = render(review({
      slots: [occupiedBlue()],
      slotVersions: { blue: versionDetails("version-blue", { version: "1.4.0", state: { rootActivity: null } }) }
    }), { onReview });
    changeSelect(container.querySelector<HTMLSelectElement>("select[aria-label='Publication channel']")!, "blue");

    expect(text(container)).toContain("Compared with blue · 1.4.0");
  });

  it("falls back to the publication's version id in the baseline when no design version was fetched for the slot", () => {
    const onReview = vi.fn(async () => undefined);
    const container = render(review({ slots: [occupiedBlue()] }), { onReview });
    changeSelect(container.querySelector<HTMLSelectElement>("select[aria-label='Publication channel']")!, "blue");

    expect(text(container)).toContain("Compared with blue · version-blue");
  });

  it("names the source of a channel occupied by another activation source instead of a publication", () => {
    const onReview = vi.fn(async () => undefined);
    const container = render(review({ slots: [withoutPublication(importedActivationSlot())] }), { onReview });

    changeSelect(container.querySelector<HTMLSelectElement>("select[aria-label='Publication channel']")!, "imported");

    expect(text(container)).toContain("Publish your changes to imported.");
    expect(text(container)).toContain("imported · occupied by artifact-reconciliation (orders-bundle) · not a Studio design version");
    expect(text(container)).toContain("Not compared: imported is occupied by an activation from artifact-reconciliation (orders-bundle)");
    expect(text(container)).not.toContain("no previous publication");
    expect(onReview).toHaveBeenCalledWith(
      expect.anything(),
      { action: "replace", slotName: "imported" },
      { mode: "automatic" });
  });

  it("blocks a foreign-owned target and asks authors to review the blocker", () => {
    const container = render(review({
      preflight: preflight({ canActivate: false, targetSlotOwner: foreignSlotOwner() })
    }));

    expect(text(container)).toContain("This channel is managed elsewhere");
    expect(text(container)).toContain("managed by artifact-reconciliation (mounted-artifacts)");
    expect(text(container)).toContain("Choose another channel");
    expect(text(container)).not.toContain("These triggers are already in use");
    expect(text(container)).toContain("Review the highlighted issue before publishing.");
    expect(button(container, "Publish").disabled).toBe(true);
  });

  it("keeps the trigger-conflicts blocker unchanged when there is no foreign owner", () => {
    const container = render(review({
      versionPreflightSupported: true,
      preflight: preflight({
        canActivate: false,
        conflicts: [{ key: "http:orders", cardinality: "exclusive", publicationId: "publication-9", slotName: "default" }]
      })
    }), { onReview: vi.fn(async () => undefined) });

    expect(text(container)).toContain("These triggers are already in use");
    expect(text(container)).toContain("1 trigger conflicts with channel default.");
    const technical = summary(container, "Technical details")!.parentElement!;
    expect(technical.dataset.open).toBe("false");
    expect(technical.textContent).toContain("http:orders");
    expect(technical.textContent).toContain("publication-9");
    expect(text(container)).not.toContain("owned by another activation source");
    expect(text(container)).toContain("Review the highlighted issue before publishing.");
    expect(container.querySelector("#publication-review-status")?.textContent).toBe("Review the highlighted issue before publishing.");
    expect(button(container, "Publish").disabled).toBe(true);
  });

  it("shows the cause-neutral message when an older host blocks with empty conflicts and no owner", () => {
    const blockedPreflight = preflight({ canActivate: false, targetSlotOwner: undefined });
    const container = render(review({ preflight: blockedPreflight }));

    expect(text(container)).toContain(publicationBlockedMessage(blockedPreflight));
    expect(text(container)).not.toContain("owned by another activation source");
    expect(text(container)).not.toContain("These triggers are already in use");
    expect(button(container, "Publish").disabled).toBe(true);
  });

  it("shows validation blockers without opening changes or options", () => {
    const container = render(review({
      phase: "validationBlocked",
      validationErrors: ["An HTTP endpoint needs a path."]
    }));
    const alert = container.querySelector("[role='alert']")!;
    expect(alert.textContent).toContain("An HTTP endpoint needs a path.");
    expect(alert.closest(".studio-disclosure-fold")).toBeNull();
    expect(container.querySelector(".studio-disclosure-fold[data-open=true]")).toBeNull();
    expect(button(container, "Publish").disabled).toBe(true);
  });

  it("does not announce a version check while draft validation blocks review", () => {
    const container = render(review({
      phase: "validationBlocked",
      versionPreflightSupported: true,
      validationErrors: ["An HTTP endpoint needs a path."]
    }));

    expect(text(container)).not.toContain("Checking your version choice");
    expect(container.querySelector("[role='alert']")?.textContent).toContain("An HTTP endpoint needs a path.");
    expect(container.querySelector("#publication-review-status")?.textContent).toBe("Fix the highlighted issues before publishing.");
  });

  it("says it is checking the workflow while selected-version evidence is missing", () => {
    const container = render(review({ versionPreflightSupported: true }), {
      onReview: vi.fn(async () => undefined)
    });

    expect(container.querySelector("#publication-review-status")?.textContent).toBe("Checking workflow…");
    expect(text(container)).not.toContain("Review the highlighted issue before publishing.");
  });

  it("does not announce a version check for an exact version with an empty new channel", () => {
    const container = render(review({
      versionPreflightSupported: true,
      versionSelection: { mode: "exact", requestedVersion: "2.3.0" }
    }));

    changeSelect(container.querySelector<HTMLSelectElement>("select[aria-label='Publication channel']")!, "__create-publication-channel__");

    expect(text(container)).toContain("Enter a channel name before publishing.");
    expect(text(container)).not.toContain("Checking your version choice");
    expect(container.querySelector("#publication-review-status")?.textContent).not.toBe("Checking workflow…");
  });

  it("uses the preflight replacement action when slot occupancy is unavailable", () => {
    const container = render(review({
      intent: { action: "replace", slotName: "blue" },
      preflight: preflight({ slotName: "blue", resolvedAction: "replace" }),
      slotsUnavailableReason: "The host could not list activation slots."
    }));

    expect(container.querySelector(".wf-publication-header p")?.textContent).toBe("Update the published workflow in blue.");
  });

  it("shows both blockers when the target is foreign-owned and has trigger conflicts", () => {
    const container = render(review({
      preflight: preflight({
        canActivate: false,
        targetSlotOwner: foreignSlotOwner(),
        conflicts: [{ key: "http:orders", cardinality: "exclusive", publicationId: "publication-9", slotName: "default" }]
      })
    }));

    expect(text(container)).toContain("This channel is managed elsewhere");
    expect(text(container)).toContain("These triggers are already in use");
    expect(text(container)).toContain("1 trigger conflicts with channel default.");
    expect(button(container, "Publish").disabled).toBe(true);
  });

  it("states that the current publication is unknown when the backend cannot provide publication slots", () => {
    const visible = render(review({ slots: [] }));
    expect(text(visible)).toContain("New channel · default · no previous publication");
    expect(visible.querySelector("[role='note']")).toBeNull();
    unmount();

    const container = render(review({ slotsUnavailableReason: activationSlotReadsUnavailableReason }));

    expect(container.querySelector("[role='note']")?.textContent).toBe(activationSlotReadsUnavailableReason);
    expect(text(container)).toContain("default · current publication unknown");
    expect(text(container)).toContain("Not compared: the current publication in this channel is unknown on this backend.");
    expect(text(container)).not.toContain("no previous publication");
    expect(text(container)).toContain("Ready to publish");
  });

  it("shows exact-version editing only when the backend advertises it", () => {
    const unsupported = render(review());
    expect(unsupported.querySelector("fieldset:not([role=presentation])")).toBeNull();
    unmount();

    const supported = render(review({
      exactVersionSupported: true,
      versionPreflightSupported: true,
      versionPreflight: {
        isReady: true,
        assignmentMode: "automatic",
        resolvedVersion: "2.0.0",
        latestVersion: "1.0.0",
        issues: []
      }
    }));
    expect(supported.querySelector("fieldset:not([role=presentation])")).not.toBeNull();
    expect(text(supported)).toContain("Next version: 2.0.0");
  });

  it("says that no new version is made when the draft equals the latest one", () => {
    const container = render(review({
      exactVersionSupported: true,
      versionPreflightSupported: true,
      versionPreflight: { isReady: true, assignmentMode: "automatic", resolvedVersion: "2.0.0", latestVersion: "2.0.0", existingVersionId: "version-2", issues: [] }
    }));

    expect(text(container)).toContain("Version 2.0.0 already matches your draft, so no new version is made.");
    expect(text(container)).not.toContain("Next version");
    expect(text(container)).not.toContain("latest changes");
  });

  it("automatically requests authoritative review when the exact version changes", () => {
    const onReview = vi.fn(async () => undefined);
    const container = render(review({
      exactVersionSupported: true,
      versionPreflightSupported: true,
      versionPreflight: {
        isReady: true,
        assignmentMode: "automatic",
        resolvedVersion: "2.0.0",
        latestVersion: "1.0.0",
        issues: []
      }
    }), { onReview });

    flushSync(() => summary(container, "Publishing options")!.click());
    const exactRadio = [...container.querySelectorAll<HTMLInputElement>("input[type='radio']")]
      .find(input => input.parentElement?.textContent?.includes("Exact version"))!;
    flushSync(() => exactRadio.click());
    const input = container.querySelector<HTMLInputElement>("input[aria-label='Exact semantic version']")!;
    setInput(input, "2.1.0-rc.1");

    expect(onReview).toHaveBeenLastCalledWith(
      expect.anything(),
      { action: "replace", slotName: "default", expectedPublicationId: "publication-default" },
      { mode: "exact", requestedVersion: "2.1.0-rc.1" });
    expect(text(container)).toContain("2.1.0-rc.1");
    const selectedVersion = container.querySelector(".wf-publication-body > .wf-publication-selection")!;
    expect(selectedVersion.textContent).toContain("2.1.0-rc.1");
    expect(selectedVersion.closest(".studio-disclosure-fold")).toBeNull();
    expect(text(container)).not.toContain("Next version: 2.0.0");
    expect(button(container, "Publish").disabled).toBe(true);
    expect(container.querySelector("#publication-review-status")?.textContent).toBe("Checking workflow…");
  });

  it("keeps a failed authoritative review stable until the author retries or changes the selection", () => {
    const onReview = vi.fn(async () => undefined);
    const container = render(review({
      preflight: undefined,
      reviewFailed: true,
      failureMessage: "Authoritative review failed. No changes were saved, promoted, or published."
    }), { onReview });

    expect(onReview).not.toHaveBeenCalled();
    flushSync(() => button(container, "Retry review").click());
    expect(onReview).toHaveBeenCalledOnce();
  });

  it("does not submit while the current review is blocked", () => {
    const onPublish = vi.fn(async () => undefined);
    const container = render(review({
      preflight: undefined,
      reviewPending: true
    }), { onPublish });

    flushSync(() => container.querySelector("form")!.dispatchEvent(
      new Event("submit", { bubbles: true, cancelable: true })));

    expect(onPublish).not.toHaveBeenCalled();
  });

  it("does not trap pointer events or modal focus after a successful publication", () => {
    const container = render(review({
      phase: "success",
      proposedVersion: "2.1.0",
      published: {
        publicationId: "publication-2",
        definitionId: "definition-1",
        versionId: "version-2",
        artifactId: "artifact-2",
        slotName: "default",
        sourceReferenceId: "reference-2",
        status: "active"
      }
    }));

    const backdrop = container.querySelector(".wf-dialog-backdrop")!;
    const dialog = container.querySelector("[role='dialog']")!;
    expect(backdrop.hasAttribute("data-pass-through")).toBe(true);
    expect(dialog.getAttribute("aria-modal")).toBe("false");
    expect(document.body.style.overflow).not.toBe("hidden");
  });

  it("keeps the review backdrop modal until publication succeeds", () => {
    const container = render(review());
    const backdrop = container.querySelector(".wf-dialog-backdrop")!;
    const dialog = container.querySelector("[role='dialog']")!;
    expect(backdrop.hasAttribute("data-pass-through")).toBe(false);
    expect(dialog.getAttribute("aria-modal")).toBe("true");
    expect(document.body.style.overflow).toBe("hidden");
  });

  it("renders success as a compact outcome with both visible footer actions", () => {
    const onOpen = vi.fn();
    const container = render(review({
      phase: "success",
      proposedVersion: "2.1.0",
      published: {
        publicationId: "publication-2",
        definitionId: "definition-1",
        versionId: "version-2",
        artifactId: "artifact-2",
        slotName: "default",
        sourceReferenceId: "reference-2",
        status: "active"
      }
    }), { onOpenPublishedExecutable: onOpen });

    expect(text(container)).toContain("Published");
    expect(text(container)).toContain("Version 2.1.0 is active");
    expect(button(container, "Close").getAttribute("data-variant")).toBe("default");
    expect(button(container, "View published workflow").getAttribute("data-variant")).toBe("primary");
    expect(document.activeElement).toBe(container.querySelector("#publication-success-title"));
    flushSync(() => button(container, "View published workflow").click());
    expect(onOpen).toHaveBeenCalledOnce();
  });

  it("restores focus to the opener when Close or Escape dismisses the success confirmation", () => {
    const opener = document.createElement("button");
    opener.textContent = "Review & publish";
    document.body.append(opener);
    opener.focus();

    const success = review({
      phase: "success",
      proposedVersion: "2.1.0",
      published: {
        publicationId: "publication-2",
        definitionId: "definition-1",
        versionId: "version-2",
        artifactId: "artifact-2",
        slotName: "default",
        sourceReferenceId: "reference-2",
        status: "active"
      }
    });
    try {
      const container = render(success, { onCancel: () => unmount() });
      expect(document.activeElement).toBe(container.querySelector("#publication-success-title"));

      flushSync(() => button(container, "Close").click());
      expect(document.activeElement).toBe(opener);
      expect(document.querySelector("[role='dialog']")).toBeNull();

      opener.focus();
      const again = render(success, { onCancel: () => unmount() });
      expect(document.activeElement).toBe(again.querySelector("#publication-success-title"));
      flushSync(() => window.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true })));
      expect(document.activeElement).toBe(opener);
      expect(document.querySelector("[role='dialog']")).toBeNull();
    } finally {
      opener.remove();
    }
  });

  it("does not move focus to Review & publish when Run is focused and the success confirmation unmounts", () => {
    const opener = document.createElement("button");
    opener.textContent = "Review & publish";
    opener.className = "studio-split-button-primary";
    const toolbar = document.createElement("header");
    toolbar.className = "wf-editor-toolbar";
    toolbar.append(opener);
    const run = document.createElement("button");
    run.textContent = "Run";
    toolbar.append(run);
    document.body.append(toolbar);
    opener.focus();

    try {
      render(review({
        phase: "success",
        proposedVersion: "2.1.0",
        published: {
          publicationId: "publication-2",
          definitionId: "definition-1",
          versionId: "version-2",
          artifactId: "artifact-2",
          slotName: "default",
          sourceReferenceId: "reference-2",
          status: "active"
        }
      }));
      run.focus();
      expect(document.activeElement).toBe(run);
      flushSync(() => unmount());
      expect(document.activeElement).toBe(run);
    } finally {
      toolbar.remove();
    }
  });

  it("prefers the captured opener over the toolbar trigger when it is still enabled", () => {
    const opener = document.createElement("button");
    opener.textContent = "Review & publish";
    document.body.append(opener);
    opener.focus();

    const toolbar = document.createElement("header");
    toolbar.className = "wf-editor-toolbar";
    const trigger = document.createElement("button");
    trigger.className = "studio-split-button-primary";
    trigger.textContent = "Toolbar Review & publish";
    toolbar.append(trigger);
    document.body.append(toolbar);

    try {
      render(review({
        phase: "success",
        proposedVersion: "2.1.0",
        published: {
          publicationId: "publication-2",
          definitionId: "definition-1",
          versionId: "version-2",
          artifactId: "artifact-2",
          slotName: "default",
          sourceReferenceId: "reference-2",
          status: "active"
        }
      }), { onCancel: () => unmount() });
      flushSync(() => button(mounted!.container, "Close").click());
      expect(document.activeElement).toBe(opener);
    } finally {
      opener.remove();
      toolbar.remove();
    }
  });

  it("restores focus to the toolbar trigger when the opener is the document body", () => {
    const toolbar = document.createElement("header");
    toolbar.className = "wf-editor-toolbar";
    const trigger = document.createElement("button");
    trigger.className = "studio-split-button-primary";
    trigger.textContent = "Review & publish";
    toolbar.append(trigger);
    document.body.append(toolbar);
    document.body.tabIndex = -1;
    document.body.focus();

    try {
      render(review({
        phase: "success",
        proposedVersion: "2.1.0",
        published: {
          publicationId: "publication-2",
          definitionId: "definition-1",
          versionId: "version-2",
          artifactId: "artifact-2",
          slotName: "default",
          sourceReferenceId: "reference-2",
          status: "active"
        }
      }), { onCancel: () => unmount() });
      flushSync(() => button(mounted!.container, "Close").click());
      expect(document.activeElement).toBe(trigger);
    } finally {
      toolbar.remove();
      document.body.removeAttribute("tabindex");
    }
  });

  it("falls back to the toolbar Review & publish trigger when the opener is gone", () => {
    const opener = document.createElement("button");
    opener.textContent = "Review & publish";
    document.body.append(opener);
    opener.focus();

    const toolbar = document.createElement("header");
    toolbar.className = "wf-editor-toolbar";
    const fallback = document.createElement("button");
    fallback.className = "studio-split-button-primary";
    fallback.textContent = "Review & publish";
    toolbar.append(fallback);
    document.body.append(toolbar);

    try {
      render(review({
        phase: "success",
        proposedVersion: "2.1.0",
        published: {
          publicationId: "publication-2",
          definitionId: "definition-1",
          versionId: "version-2",
          artifactId: "artifact-2",
          slotName: "default",
          sourceReferenceId: "reference-2",
          status: "active"
        }
      }), { onCancel: () => unmount() });
      opener.remove();
      flushSync(() => button(mounted!.container, "Close").click());
      expect(document.activeElement).toBe(fallback);
    } finally {
      opener.remove();
      toolbar.remove();
    }
  });

  it("renders retained-promotion recovery without the review form", () => {
    const container = render(review({
      phase: "partialFailure",
      proposedVersion: "2.1.0",
      promotedVersionId: "version-2",
      failureMessage: "Activation timed out. The promoted version was retained."
    }));

    expect(text(container)).toContain("Version 2.1.0 was retained. Channel default was not activated.");
    expect(button(container, "Retry publication")).toBeDefined();
    expect(button(container, "Close")).toBeDefined();
    expect(container.querySelector("select[aria-label='Publication channel']")).toBeNull();
    expect(document.activeElement).toBe(container.querySelector("#publication-recovery-title"));
  });

  it("shows the unsupported reason without a retry action", () => {
    const container = render(review({
      phase: "partialFailure", promotedVersionId: "version-2", publicationUnsupported: true,
      failureMessage: "Delay is unavailable on this host."
    }));
    expect(text(container)).toContain("Delay is unavailable on this host.");
    expect(text(container)).not.toContain("Retry publication");
    expect(button(container, "Close")).toBeDefined();
  });

  it("uses a fixed three-region shell so body alerts cannot displace the footer", () => {
    const container = render(review({
      phase: "savedFailure",
      validationErrors: ["A".repeat(400)],
      failureMessage: "The draft was saved. No version or publication was created."
    }));
    const form = container.querySelector("form")!;

    expect(form.children[0].classList.contains("wf-publication-header")).toBe(true);
    expect(form.children[1].classList.contains("wf-publication-body")).toBe(true);
    expect(form.children[2].classList.contains("wf-publication-footer")).toBe(true);
    expect(form.children[2].classList.contains("studio-dialog-footer")).toBe(true);
    expect(form.children[2].classList.contains("wf-dialog-actions")).toBe(true);
    expect(button(container, "Close")).toBeDefined();
  });
});

function render(
  value: PublicationReviewState,
  options: {
    busy?: boolean;
    onReview?: (
      review: PublicationReviewState,
      intent: PublicationIntent,
      version: PublicationVersionSelection
    ) => Promise<void>;
    onPublish?: (intent: PublicationIntent, version?: PublicationVersionSelection) => Promise<void>;
    onOpenPublishedExecutable?: () => void;
    onCancel?: () => void;
  } = {}
) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  mounted = { root, container };
  flushSync(() => root.render(
    <PublicationReviewDialog
      review={value}
      busy={options.busy ?? false}
      onReview={options.onReview}
      onPublish={options.onPublish ?? vi.fn(async () => undefined)}
      onCancel={options.onCancel ?? (() => undefined)}
      onOpenPublishedExecutable={options.onOpenPublishedExecutable}
    />));
  return container;
}

function unmount() {
  if (!mounted) return;
  flushSync(() => mounted!.root.unmount());
  mounted.container.remove();
  mounted = null;
}

function review(overrides: Partial<PublicationReviewState> = {}): PublicationReviewState {
  const value = createPublicationReview({
    draft: draft(),
    details: null,
    slotVersions: {},
    policy: { defaultAction: "replace", defaultSlotName: "default", source: "host" },
    slots: [publishedSlot("default")],
    catalog: []
  });
  const state = {
    ...value,
    preflight: preflight(),
    ...overrides
  };
  const publicationId = state.intent.action === "replace"
    ? state.slots.find(slot => slot.slotName === state.intent.slotName)?.publication?.publicationId
    : undefined;
  if (publicationId) state.intent = { ...state.intent, expectedPublicationId: publicationId };
  return state;
}

function reviewWithLocalTrigger(overrides: Partial<PublicationReviewState> = {}): PublicationReviewState {
  const state = review(overrides);
  state.catalog = [localTrigger];
  state.triggerActivityVersionIds = [localTrigger.activityVersionId];
  state.draftSnapshot.state.rootActivity = {
    nodeId: "trigger-root",
    activityVersionId: localTrigger.activityVersionId,
    inputs: [],
    outputs: []
  };
  return state;
}

function draft(): WorkflowDraft {
  return {
    id: "draft-1",
    definitionId: "definition-1",
    sourceVersionId: "version-1",
    state: { rootActivity: { nodeId: "root", activityVersionId: "root-v1", inputs: [], outputs: [] } },
    layout: [],
    validationErrors: []
  };
}

const preflight = publicationPreflight;

function occupiedBlue() {
  return publishedSlot("blue");
}

function button(container: HTMLElement, label: string) {
  return [...container.querySelectorAll<HTMLButtonElement>("button")]
    .find(candidate => candidate.textContent === label)!;
}

function summary(container: HTMLElement, label: string) {
  return [...container.querySelectorAll<HTMLElement>("button[aria-expanded]")]
    .find(candidate => candidate.textContent === label);
}

function changeSelect(select: HTMLSelectElement, value: string) {
  flushSync(() => {
    const setter = Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, "value")!.set!;
    setter.call(select, value);
    select.dispatchEvent(new Event("change", { bubbles: true }));
  });
}

function setInput(input: HTMLInputElement, value: string) {
  flushSync(() => {
    const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!;
    setter.call(input, value);
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

function text(container: HTMLElement) {
  return container.textContent ?? "";
}

const localTrigger = {
  activityVersionId: "test-http-trigger-v1",
  activityTypeKey: "Test.HttpTrigger",
  version: "1.0.0",
  category: "Triggers",
  displayName: "HTTP Trigger",
  executionType: "Trigger",
  inputs: [],
  outputs: []
} satisfies ActivityCatalogItem;
