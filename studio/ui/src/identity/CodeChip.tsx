import React, { useEffect, useRef, useState } from "react";
import { Check, Copy } from "lucide-react";
import { copyText } from "./copyText";
import "./CodeChip.css";

export interface StudioCodeChipProps {
  children: React.ReactNode;
  copyValue?: string;
  copyLabel?: string;
  className?: string;
}

/**
 * Recessed inline monospace chip for configuration keys, endpoints and identifiers,
 * with an optional one-click copy action.
 */
export function StudioCodeChip({
  children,
  copyValue,
  copyLabel,
  className
}: StudioCodeChipProps) {
  const [copyState, setCopyState] = useState<"idle" | "copied" | "failed">("idle");
  const generation = useRef(0);

  useEffect(() => {
    setCopyState("idle");
    const ref = generation;
    return () => {
      ref.current++;
    };
  }, [copyValue]);

  useEffect(() => {
    if (copyState === "idle") return;
    const timeout = window.setTimeout(() => setCopyState("idle"), 1_600);
    return () => window.clearTimeout(timeout);
  }, [copyState]);

  async function handleCopy() {
    if (!copyValue) return;
    const origin = generation.current;
    try {
      await copyText(copyValue);
      if (origin === generation.current) setCopyState("copied");
    } catch {
      if (origin === generation.current) setCopyState("failed");
    }
  }

  const label = copyLabel ?? (copyValue ? `Copy ${copyValue}` : "Copy value");
  const announcement = copyState === "copied"
    ? "Copied to clipboard"
    : copyState === "failed"
      ? "Could not copy to clipboard"
      : "";

  return (
    <span className={["studio-code-chip", className].filter(Boolean).join(" ")}>
      <code className="studio-code-chip-value">{children}</code>
      {copyValue ? (
        <>
          <button
            type="button"
            className="studio-code-chip-copy"
            aria-label={label}
            title={label}
            data-copied={copyState === "copied" ? "true" : undefined}
            onClick={() => void handleCopy()}
          >
            {copyState === "copied" ? <Check size={12} aria-hidden="true" /> : <Copy size={12} aria-hidden="true" />}
          </button>
          <span className="studio-code-chip-status" role="status" aria-live="polite">
            {announcement}
          </span>
        </>
      ) : null}
    </span>
  );
}
