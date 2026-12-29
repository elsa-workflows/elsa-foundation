import { useEffect, useState } from "react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { ApiCapabilityUnavailableError } from "../shared/capabilities";

type HostStrategies<T> =
  | { status: "loading" }
  | { status: "ready"; catalog: T }
  | { status: "unavailable" }
  | { status: "error" };

/** Loads the strategies a host offers. `load` has to be a stable function, because a new one loads them again. */
export function useHostStrategies<T>(load: (context: StudioEndpointContext) => Promise<T>, context: StudioEndpointContext) {
  const [attempt, setAttempt] = useState(0);
  const [state, setState] = useState<HostStrategies<T>>({ status: "loading" });

  useEffect(() => {
    let cancelled = false;
    setState({ status: "loading" });
    load(context).then(
      catalog => {
        if (!cancelled) setState({ status: "ready", catalog });
      },
      error => {
        if (!cancelled) {
          setState({ status: error instanceof ApiCapabilityUnavailableError ? "unavailable" : "error" });
        }
      }
    );
    return () => {
      cancelled = true;
    };
  }, [attempt, context, load]);

  return { state, retry: () => setAttempt(current => current + 1) };
}

/** A strategy section while there is no list to choose from. It shows the stored strategy and why it cannot be changed. */
export function UnlistedStrategySection({ heading, label, labelPlural, stored, status, retry }: {
  heading: string;
  label: string;
  labelPlural: string;
  stored: string;
  status: "loading" | "unavailable" | "error";
  retry(): void;
}) {
  return (
    <section className="wf-properties-section">
      <h3>{heading}</h3>
      <dl className="wf-properties-info">
        <dt>{label}</dt>
        <dd><output>{stored}</output></dd>
      </dl>
      {status === "loading" ? (
        <p className="wf-properties-strategy-status wf-muted" role="status">Loading {labelPlural.toLowerCase()}… The stored selection is unchanged.</p>
      ) : status === "unavailable" ? (
        <p className="wf-properties-strategy-status wf-muted" role="status">{label} discovery is not available from this host. The stored selection is unchanged.</p>
      ) : (
        <p className="wf-properties-strategy-status is-error" role="alert">
          {labelPlural} could not be loaded. The stored selection is unchanged.{" "}
          <button type="button" onClick={retry}>Retry</button>
        </p>
      )}
    </section>
  );
}
