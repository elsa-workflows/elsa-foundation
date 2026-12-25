import { useEffect, useState, type FormEvent } from "react";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StudioButton, StudioDialog, StudioDialogFooter, StudioRadioGroup } from "@elsa-workflows/studio-ui";
import { listPublicationSlots, unpublishReviewedSlot, type PublicationSlot } from "../publishing/publishingApi";

interface ExecutablePublicationSlotMatch {
  definitionId: string;
  slot: PublicationSlot;
}

function executablePublicationSlotMatchKey(match: ExecutablePublicationSlotMatch) {
  return JSON.stringify([match.definitionId, match.slot.slotName, match.slot.activeActivationId, match.slot.revision]);
}

export function UnpublishExecutableDialog({ context, artifactId, definitionIds, definitionNames, onClose, onUnpublished }: {
  context: StudioEndpointContext;
  artifactId: string;
  definitionIds: string[];
  definitionNames: ReadonlyMap<string, string>;
  onClose(): void;
  onUnpublished(match: ExecutablePublicationSlotMatch): Promise<void>;
}) {
  const [loadState, setLoadState] = useState<"loading" | "ready" | "failed">("loading");
  const [matches, setMatches] = useState<ExecutablePublicationSlotMatch[]>([]);
  const [selectedMatchKey, setSelectedMatchKey] = useState<string | null>(null);
  const [readError, setReadError] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState(false);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    let active = true;
    setLoadState("loading");
    setMatches([]);
    setSelectedMatchKey(null);
    setReadError("");
    setError("");
    void Promise.all(definitionIds.map(async definitionId => {
      const view = await listPublicationSlots(context, definitionId);
      if (!view.available) throw new Error(view.reason);
      return view.slots
        .filter(slot => Boolean(slot.activeActivationId) && slot.publication?.artifactId === artifactId)
        .map(slot => ({ definitionId, slot }));
    })).then(results => {
      if (!active) return;
      const candidates = results.flat().sort((left, right) =>
        left.definitionId.localeCompare(right.definitionId)
        || left.slot.slotName.localeCompare(right.slot.slotName));
      setMatches(candidates);
      setSelectedMatchKey(!notice && candidates.length === 1 ? executablePublicationSlotMatchKey(candidates[0]) : null);
      setLoadState("ready");
    }).catch(caught => {
      if (!active) return;
      setReadError(caught instanceof Error ? caught.message : String(caught));
      setLoadState("failed");
    });
    return () => { active = false; };
  }, [artifactId, context, definitionIds, notice, reload]);

  const selectedMatch = matches.find(match => executablePublicationSlotMatchKey(match) === selectedMatchKey) ?? null;

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedMatch || loadState !== "ready" || busy) return;
    setBusy(true);
    setError("");
    try {
      await unpublishReviewedSlot(context, selectedMatch.definitionId, selectedMatch.slot.slotName, selectedMatch.slot.revision);
      await onUnpublished(selectedMatch);
    } catch (caught) {
      if (caught instanceof StudioHttpError && caught.status === 409) {
        setNotice("This slot changed after you reviewed it. The current live slots have been reloaded; review and confirm again.");
        setSelectedMatchKey(null);
        setLoadState("loading");
        setReload(current => current + 1);
      } else {
        setError(caught instanceof Error ? caught.message : String(caught));
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <StudioDialog open title="Unpublish publication slot" description="Choose the live publication slot that currently serves this artifact."
      onClose={onClose} dismissDisabled={busy} dismissOnOutsideClick={false}
      onSubmit={event => { void submit(event); }}
      footer={<StudioDialogFooter
        onCancel={onClose}
        cancelDisabled={busy}
        confirmLabel={busy ? "Unpublishing…" : "Unpublish"}
        confirmDisabled={busy || loadState !== "ready" || !selectedMatch}
      />}>
      <div className="wf-run-input-list">
        <p>Unpublishing a slot stops new runs from starting through that slot. Existing runs and other publication slots are unaffected.</p>
        {notice ? <p role="status">{notice}</p> : null}
        {loadState === "loading" ? <p role="status">Checking live publication slots…</p> : null}
        {loadState === "failed" ? (
          <div role="alert">
            <p>Couldn't verify which live slots serve this artifact. {readError}</p>
            <StudioButton type="button" disabled={busy} onClick={() => { setNotice(""); setReload(current => current + 1); }}>Reload slots</StudioButton>
          </div>
        ) : null}
        {loadState === "ready" && matches.length === 0 ? <p role="status">No live publication slots currently serve this artifact.</p> : null}
        {loadState === "ready" && matches.length > 0 ? (
          <StudioRadioGroup label="Publication slot" value={selectedMatchKey ?? ""} disabled={busy} onChange={setSelectedMatchKey}
            options={matches.map(match => ({
              value: executablePublicationSlotMatchKey(match),
              label: `${definitionNames.get(match.definitionId) ?? match.definitionId} (${match.definitionId}) · Slot ${match.slot.slotName}`
            }))} />
        ) : null}
        {selectedMatch ? (
          <p role="note">
            Confirming will stop new runs through {definitionNames.get(selectedMatch.definitionId) ?? selectedMatch.definitionId} · slot {selectedMatch.slot.slotName}. Existing runs and other slots will continue unaffected.
          </p>
        ) : null}
        {error ? <p role="alert">Couldn't unpublish this slot. {error}</p> : null}
      </div>
    </StudioDialog>
  );
}
