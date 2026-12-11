import { useEffect, useState } from "react";

// setTimeout runs a longer delay immediately, so a far deadline is reached in steps.
const maximumTimerDelay = 2_147_483_647;

/**
 * Whether an ISO deadline, such as a Test Run's `expiresAt`, has passed. The value turns true when the deadline
 * passes while the component stays mounted. A missing or unparsable deadline never expires.
 */
export function useHasExpired(expiresAt: string | null | undefined) {
  const deadline = expiresAt ? Date.parse(expiresAt) : Number.NaN;
  const [passed, setPassed] = useState<number | null>(() => Number.isFinite(deadline) && deadline <= Date.now() ? deadline : null);

  useEffect(() => {
    if (!Number.isFinite(deadline)) return;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const check = () => {
      const remaining = deadline - Date.now();
      if (remaining <= 0) setPassed(deadline);
      else timer = setTimeout(check, Math.min(remaining, maximumTimerDelay));
    };
    check();
    return () => clearTimeout(timer);
  }, [deadline]);

  // Comparing during render also covers a new deadline that has already passed and a timer delayed by system sleep.
  return Number.isFinite(deadline) && (passed === deadline || deadline <= Date.now());
}

/**
 * Whether a Test Run has expired: its `expiresAt` passed, the server reported it expired, or an observation read found
 * it expired. An expired Test Run cannot be read any more, so Studio stops offering actions that read or change it.
 */
export function useTestRunExpired(view: { expiresAt?: string | null; status?: string } | null | undefined, observationStatus?: string) {
  const deadlinePassed = useHasExpired(view?.expiresAt);
  return deadlinePassed || view?.status === "Expired" || observationStatus === "expired";
}
