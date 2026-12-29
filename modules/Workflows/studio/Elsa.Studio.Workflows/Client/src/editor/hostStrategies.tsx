import { useEffect, useState } from "react";
import { StudioButton } from "@elsa-workflows/studio-ui";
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

/** A strategy field while there is no list to choose from. It shows the stored strategy and why it cannot be changed. */
export function UnlistedStrategyField({ label, labelPlural, stored, status, retry }: {
  label: string;
  labelPlural: string;
  stored: string;
  status: "loading" | "unavailable" | "error";
  retry(): void;
}) {
  return (
    <div className="wf-properties-unlisted">
      <dl className="wf-properties-facts"><div><dt>{label}</dt><dd>{stored}</dd></div></dl>
      {status === "loading" ? <p className="wf-properties-status" role="status">Loading {labelPlural.toLowerCase()}…</p>
        : status === "unavailable" ? <p className="wf-properties-status" role="status">This host does not list its {labelPlural.toLowerCase()}, so this can't be changed here.</p>
        : <p className="wf-properties-status is-error" role="alert">
            {labelPlural} could not be loaded. <StudioButton size="sm" onClick={retry}>Retry</StudioButton>
          </p>}
    </div>
  );
}
