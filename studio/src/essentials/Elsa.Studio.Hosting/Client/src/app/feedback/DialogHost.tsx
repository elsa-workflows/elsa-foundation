import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import { StudioDialog, StudioField } from "@elsa-workflows/studio-ui";
import type { StudioDialogRequest } from "@elsa-workflows/studio-sdk";
import { dialogController } from "../dialogs";

/**
 * Single host-rendered surface for `api.dialogs.confirm/prompt/alert`. Subscribes to the
 * shared dialog controller and renders the head request in a `StudioDialog`.
 */
export function DialogHost() {
  const request = useSyncExternalStore(dialogController.subscribe, dialogController.getCurrent, dialogController.getCurrent);

  // If this surface tears down while dialogs are pending, settle them as cancelled so no caller hangs.
  useEffect(() => () => dialogController.cancelAll(), []);

  function close() {
    // Esc / overlay click / dismiss — resolve as cancel for the active request.
    if (request) {
      dialogController.respond(request.id, request.kind === "prompt" ? null : false);
    }
  }

  return (
    <StudioDialog
      open={request != null}
      onClose={close}
      title={request?.title || (request ? defaultTitleForKind(request.kind) : "")}
      hideTitle={!request?.title}
      description={request?.message}
      hideCloseButton
    >
      {request ? <DialogBody key={request.id} request={request} /> : null}
    </StudioDialog>
  );
}

function DialogBody({ request }: { request: StudioDialogRequest }) {
  const [value, setValue] = useState(request.defaultValue ?? "");
  const inputRef = useRef<HTMLInputElement>(null);
  // The dialog focuses the input when it opens. When this question follows another one, it was open already.
  useEffect(() => { if (document.activeElement === document.body) inputRef.current?.focus(); }, []);
  const isPrompt = request.kind === "prompt";
  const isAlert = request.kind === "alert";

  function confirm() {
    dialogController.respond(request.id, isPrompt ? value : true);
  }

  function cancel() {
    dialogController.respond(request.id, isPrompt ? null : false);
  }

  return (
    <form
      className="studio-dialog-body"
      onSubmit={event => {
        event.preventDefault();
        confirm();
      }}
    >
      {isPrompt ? (
        <StudioField label={request.title ?? request.message}><input
          ref={inputRef}
          className="studio-dialog-input"
          value={value}
          placeholder={request.placeholder}
          aria-label={request.title ?? request.message}
          onChange={event => setValue(event.target.value)}
        /></StudioField>
      ) : null}

      <div className="studio-dialog-actions">
        {!isAlert ? (
          <button type="button" className="studio-button" onClick={cancel}>
            {request.cancelLabel ?? "Cancel"}
          </button>
        ) : null}
        <button type="submit" className="studio-button studio-dialog-confirm" data-tone={request.tone ?? "default"}>
          {request.confirmLabel ?? (isAlert ? "OK" : "Confirm")}
        </button>
      </div>
    </form>
  );
}

function defaultTitleForKind(kind: StudioDialogRequest["kind"]) {
  if (kind === "prompt") {
    return "Enter a value";
  }

  if (kind === "alert") {
    return "Notice";
  }

  return "Confirm";
}
