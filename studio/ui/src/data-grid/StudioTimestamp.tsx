import React, { useEffect, useState } from "react";
import { formatStudioDate, formatStudioDateParts, formatStudioShortDate, useStudioTimeZone } from "@elsa-workflows/studio-sdk";

export type StudioTimestampFormat = "stacked" | "short" | "time" | "date-time" | "relative";

/** Locale-aware inline timestamp for plain-text content such as confirmation messages. */
export function formatStudioDateTime(value: string | null, fallback: string): string {
  const date = value ? new Date(value) : null;
  return date && Number.isFinite(date.getTime()) ? formatStudioDate(date) : fallback;
}

function formatRelativeStudioTime(date: Date, nowMs: number, fallbackDate: string): string {
  const diffSeconds = Math.round((date.getTime() - nowMs) / 1000);
  const absSeconds = Math.abs(diffSeconds);
  if (absSeconds < 45) return diffSeconds <= 0 ? "just now" : "in a moment";
  const rtf = typeof Intl !== "undefined" && typeof Intl.RelativeTimeFormat === "function"
    ? new Intl.RelativeTimeFormat(undefined, { numeric: "auto" })
    : null;
  if (absSeconds < 3_600) {
    const minutes = Math.round(diffSeconds / 60);
    return rtf ? rtf.format(minutes, "minute") : minutes < 0 ? `${Math.abs(minutes)}m ago` : `in ${minutes}m`;
  }
  if (absSeconds < 86_400) {
    const hours = Math.round(diffSeconds / 3_600);
    return rtf ? rtf.format(hours, "hour") : hours < 0 ? `${Math.abs(hours)}h ago` : `in ${hours}h`;
  }
  if (absSeconds < 30 * 86_400) {
    const days = Math.round(diffSeconds / 86_400);
    return rtf ? rtf.format(days, "day") : days < 0 ? `${Math.abs(days)}d ago` : `in ${days}d`;
  }
  return fallbackDate;
}

export function StudioTimestamp({ value, fallback = null, invalidFallback, format = "stacked" }: {
  value?: string | null;
  /**
   * - `stacked` (default): localized date above time + UTC offset.
   * - `short`: day and time to the minute, such as "Today, 8:53 PM", for lists (full date & UTC offset in tooltip).
   * - `date-time`: inline localized date, time, seconds, and UTC offset.
   * - `time`: compact tabular monospace clock time with seconds (full date & UTC offset in tooltip).
   * - `relative`: concise human-relative wording (full date & UTC offset in tooltip).
   */
  format?: StudioTimestampFormat;
  fallback?: React.ReactNode;
  invalidFallback?: React.ReactNode;
}) {
  const preference = useStudioTimeZone();
  const [nowMs, setNowMs] = useState(() => Date.now());

  useEffect(() => {
    if (format !== "relative" && format !== "short") return;
    setNowMs(Date.now());
    const id = window.setInterval(() => setNowMs(Date.now()), 30_000);
    return () => window.clearInterval(id);
  }, [format, value]);

  if (!value) return <>{fallback}</>;

  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return <>{invalidFallback ?? fallback ?? value}</>;

  const parts = formatStudioDateParts(date, preference);
  if (format === "relative") {
    return (
      <time className="studio-timestamp studio-timestamp--relative" dateTime={value} title={parts.dateTime}>
        {formatRelativeStudioTime(date, nowMs, parts.date)}
      </time>
    );
  }
  if (format === "short") {
    const text = formatStudioShortDate(date, new Date(nowMs), preference);
    return (
      <time className="studio-timestamp studio-timestamp--short" dateTime={value} title={parts.dateTime}>
        {text.charAt(0).toLocaleUpperCase() + text.slice(1)}
      </time>
    );
  }
  if (format === "time") {
    return (
      <time className="studio-timestamp studio-timestamp--time" dateTime={value} title={parts.dateTime}>
        {parts.clock}
      </time>
    );
  }
  if (format === "date-time") {
    return (
      <time className="studio-timestamp studio-timestamp--inline" dateTime={value} title={parts.dateTime}>
        {parts.dateTime}
      </time>
    );
  }

  return (
    <time className="studio-timestamp" dateTime={value} title={parts.dateTime}>
      <span className="studio-timestamp-date">{parts.date}</span>
      <span className="studio-timestamp-time">{parts.time}</span>
    </time>
  );
}
