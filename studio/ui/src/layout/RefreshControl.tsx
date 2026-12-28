import React, { useCallback, useEffect, useId, useMemo, useRef, useState } from "react";
import { RefreshCw } from "lucide-react";
import { StudioSplitButton } from "../disclosure/OverflowMenu";
import { StudioIconButton } from "../forms/Button";

export interface StudioRefreshIntervalOption {
  label: string;
  delay: number;
}

export interface StudioRefreshContribution {
  id: string;
  label: string;
  onRefresh(): void | Promise<void>;
  refreshing?: boolean;
  disabled?: boolean;
  autoRefresh?: boolean;
  active?: boolean;
  buttonRef?: React.Ref<HTMLButtonElement>;
  /** Controlled polling interval in ms (0 = off). When `onIntervalChange` is supplied, the caller owns the timer. */
  intervalMs?: number;
  onIntervalChange?(intervalMs: number): void;
  /** Custom interval menu choices for the split-button dropdown. */
  intervals?: readonly StudioRefreshIntervalOption[];
}

const defaultIntervals: readonly StudioRefreshIntervalOption[] = [
  { label: "Manual", delay: 0 },
  { label: "Every 15 seconds", delay: 15_000 },
  { label: "Every 30 seconds", delay: 30_000 },
  { label: "Every minute", delay: 60_000 },
  { label: "Every 5 minutes", delay: 300_000 }
];

export function StudioRefreshControl({ refresh }: { refresh: StudioRefreshContribution }) {
  const intervalId = useId();
  const errorId = useId();
  const latestRefresh = useRef(refresh);
  latestRefresh.current = refresh;
  const mountedRef = useRef(false);
  const pendingRef = useRef(false);
  const timerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const [pending, setPending] = useState(false);
  const [completion, setCompletion] = useState(0);
  const [uncontrolledInterval, setUncontrolledInterval] = useState(0);
  const [visible, setVisible] = useState(() => typeof document === "undefined" || !document.hidden);
  const [error, setError] = useState(false);
  const autoEnabled = refresh.autoRefresh === true;
  const controlledInterval = refresh.onIntervalChange !== undefined;
  const interval = controlledInterval ? (refresh.intervalMs ?? 0) : uncontrolledInterval;
  const intervalOptions = refresh.intervals ?? defaultIntervals;
  const busy = pending || Boolean(refresh.refreshing);
  const selectedOption = intervalOptions.find(option => option.delay === interval);

  const clearTimer = useCallback(() => {
    if (timerRef.current !== null) {
      clearTimeout(timerRef.current);
      timerRef.current = null;
    }
  }, []);

  useEffect(() => {
    mountedRef.current = true;
    const onVisibilityChange = () => {
      if (document.hidden) clearTimer();
      setVisible(!document.hidden);
    };
    document.addEventListener("visibilitychange", onVisibilityChange);
    return () => {
      mountedRef.current = false;
      clearTimer();
      document.removeEventListener("visibilitychange", onVisibilityChange);
    };
  }, [clearTimer]);

  const runRefresh = useCallback(async (automatic: boolean) => {
    const current = latestRefresh.current;
    if (!mountedRef.current || pendingRef.current || current.refreshing || current.disabled) return;
    if (automatic && (current.autoRefresh !== true || current.active === false || document.hidden)) return;
    clearTimer();
    pendingRef.current = true;
    setPending(true);
    setError(false);
    try {
      await current.onRefresh();
    } catch {
      if (mountedRef.current) {
        setError(true);
        if (!controlledInterval) setUncontrolledInterval(0);
      }
    } finally {
      if (mountedRef.current) {
        pendingRef.current = false;
        setPending(false);
        setCompletion(value => value + 1);
      }
    }
  }, [clearTimer, controlledInterval]);

  useEffect(() => {
    if (!autoEnabled && !controlledInterval) setUncontrolledInterval(0);
  }, [autoEnabled, controlledInterval]);

  useEffect(() => {
    if (controlledInterval || !autoEnabled || interval === 0 || busy || refresh.disabled || refresh.active === false || !visible) return;
    timerRef.current = setTimeout(() => {
      timerRef.current = null;
      void runRefresh(true);
    }, interval);
    return clearTimer;
  }, [controlledInterval, autoEnabled, interval, busy, completion, refresh.disabled, refresh.active, visible, clearTimer, runRefresh]);

  const describedBy = [autoEnabled && interval > 0 && selectedOption ? intervalId : "", error ? errorId : ""].filter(Boolean).join(" ") || undefined;
  const menuItems = useMemo(() => intervalOptions.map(option => ({
    id: `interval-${option.delay}`,
    label: option.label,
    selection: { type: "radio" as const, checked: interval === option.delay },
    onSelect: () => {
      if (interval !== option.delay) clearTimer();
      if (controlledInterval) latestRefresh.current.onIntervalChange?.(option.delay);
      else setUncontrolledInterval(option.delay);
      setError(false);
    }
  })), [interval, intervalOptions, controlledInterval, clearTimer]);

  return (
    <div className="studio-refresh-control" data-studio-slot="studio.page-header.refresh">
      <div className="studio-refresh-buttons" data-split={autoEnabled ? "true" : undefined}>
        {autoEnabled ? (
          <StudioSplitButton
            size="md"
            disabled={Boolean(refresh.disabled)}
            ariaLabel={`${refresh.label}: refresh interval`}
            menuLabel={`${refresh.label}: refresh interval`}
            triggerClassName="studio-refresh-trigger"
            popoverClassName="studio-refresh-popover"
            minWidth={192}
            items={menuItems}
            primaryAction={{
              label: <RefreshCw size={16} aria-hidden="true" />,
              groupLabel: "Automatic refresh",
              ariaLabel: refresh.label,
              title: refresh.label,
              variant: "default",
              className: "studio-refresh-main",
              buttonRef: refresh.buttonRef,
              ariaBusy: busy,
              ariaDisabled: busy || undefined,
              ariaDescribedBy: describedBy,
              onSelect: () => void runRefresh(false)
            }}
          />
        ) : (
          <StudioIconButton
            ref={refresh.buttonRef}
            size="md"
            className="studio-refresh-main"
            aria-label={refresh.label}
            aria-busy={busy}
            aria-describedby={describedBy}
            disabled={refresh.disabled}
            aria-disabled={busy || undefined}
            onClick={() => void runRefresh(false)}
          >
            <RefreshCw size={16} aria-hidden="true" />
          </StudioIconButton>
        )}
        {autoEnabled && interval > 0 && selectedOption && (
          <span id={intervalId} className="studio-refresh-interval">{selectedOption.label}</span>
        )}
      </div>
      {error && (
        <span id={errorId} className="studio-refresh-error" role="alert">
          Refresh failed. Try again or choose an interval to re-enable automatic refresh.
        </span>
      )}
    </div>
  );
}