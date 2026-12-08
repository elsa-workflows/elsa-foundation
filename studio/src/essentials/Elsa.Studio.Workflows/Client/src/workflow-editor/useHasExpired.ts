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
