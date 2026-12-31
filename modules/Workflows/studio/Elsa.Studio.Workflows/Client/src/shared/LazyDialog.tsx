import { Suspense, type ReactNode } from "react";

/** Holds a dialog whose code loads later. On a slow connection it tells the user that the dialog is coming. */
export function LazyDialog({ label, children }: { label: string; children: ReactNode }) {
  return <Suspense fallback={<div className="wf-lazy-dialog-status" role="status">Loading {label}…</div>}>{children}</Suspense>;
}
