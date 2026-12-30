import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { formatStudioDate, formatStudioDateParts, formatStudioShortDate, getStudioTimeZonePreference, isStudioTimeZone, localDateTimeToIso, setStudioTimeZonePreference, studioLocalDateTime, studioTimeZoneStorageKey, useStudioTimeZone } from "../sdk/timeZone";

beforeEach(() => { localStorage.clear(); setStudioTimeZonePreference("browser"); });
afterEach(() => { vi.restoreAllMocks(); setStudioTimeZonePreference("browser"); localStorage.clear(); });

describe("Studio date conversion", () => {
  it.each([
    ["2026-01-15T12:30", "Europe/Amsterdam", "2026-01-15T12:30+01:00"],
    ["2026-07-15T12:30", "Europe/Amsterdam", "2026-07-15T12:30+02:00"],
    ["2026-07-15T12:30", "UTC", "2026-07-15T12:30+00:00"],
    ["2026-10-25T02:30", "Europe/Amsterdam", "2026-10-25T02:30+02:00"],
    ["2026-07-15T12:30:01.1234567", "UTC", "2026-07-15T12:30:01.1234567+00:00"],
    ["2026-01-15T12:30+05:45", "Europe/Amsterdam", "2026-01-15T12:30+05:45"]
  ])("uses the offset for %s in %s", (value, zone, expected) => expect(localDateTimeToIso(value, zone)).toBe(expected));

  it.each(["2026-02-30T12:30", "2026-01-15T24:00", "0000-01-01T00:00Z", "2026-07-15T12:30+23:59", "2026-07-15T12:30+14:01", "0001-01-01T00:00+14:00", "9999-12-31T23:59:59-14:00"])("refuses an impossible or out-of-range date %s", value => expect(() => localDateTimeToIso(value, "UTC")).toThrow(RangeError));
  it("refuses a DST gap instead of moving the user's time", () => expect(() => localDateTimeToIso("2026-03-29T02:30", "Europe/Amsterdam")).toThrow("does not exist"));
  it("preserves precision and the later repeated-hour instant on unchanged edits", () => {
    const original = "2026-10-25T01:30:00.1234567Z";
    const wall = studioLocalDateTime(original, "Europe/Amsterdam");
    expect(wall).toBe("2026-10-25T02:30:00.1234567");
    expect(localDateTimeToIso(wall, "Europe/Amsterdam", original)).toBe("2026-10-25T02:30:00.1234567+01:00");
  });
  it.each([
    ["2026-12-29T19:53:50Z", 0],
    ["2026-12-29T22:59:59Z", 0],
    ["2026-12-29T23:00:00Z", 1],
    ["2026-12-28T00:11:03Z", -1]
  ])("names the day of %s in the selected zone", (value, daysFromToday) => {
    const day = new Intl.RelativeTimeFormat(undefined, { numeric: "auto" }).format(daysFromToday, "day");
    const time = new Intl.DateTimeFormat(undefined, { timeZone: "Europe/Amsterdam", timeStyle: "short" }).format(new Date(value));
    expect(formatStudioShortDate(new Date(value), new Date("2026-12-29T20:51:00Z"), "Europe/Amsterdam")).toBe(`${day}, ${time}`);
  });
  it.each([
    ["2026-12-27T22:11:03Z", undefined],
    ["2026-12-31T23:30:00Z", 2027],
    ["2025-12-29T19:53:50Z", 2025]
  ])("shows the year of %s only when it isn't this year", (value, year) => {
    const text = formatStudioShortDate(new Date(value), new Date("2026-12-29T20:51:00Z"), "Europe/Amsterdam");
    expect(text.match(/\d{4}/)?.[0]).toBe(year?.toString());
  });
  it("shows explicit offsets including historical second offsets", () => {
    expect(formatStudioDate("2026-01-15T12:30:00Z", "Europe/Amsterdam")).toContain("UTC+01:00");
    expect(formatStudioDate("2026-07-15T12:30:00Z", "Europe/Amsterdam")).toContain("UTC+02:00");
    expect(formatStudioDate("1900-01-01T00:00:00Z", "Europe/Paris")).toContain("UTC+00:09:21");
    expect(formatStudioDate("bad date", "UTC")).toBe("bad date");
  });
  it("offers the clock time and the offset apart for a list that names the offset once", () => {
    const parts = formatStudioDateParts(new Date("2026-07-15T12:30:00Z"), "Europe/Amsterdam");
    expect(parts.offset).toBe("UTC+02:00");
    expect(parts.time).toBe(`${parts.clock} ${parts.offset}`);
  });
  it("keeps the era visible when a minimum .NET instant crosses into BCE in the selected zone", () => {
    const instant = "0001-01-01T00:00:00Z";
    const date = new Date(instant);
    const expectedEra = new Intl.DateTimeFormat(undefined, { calendar: "gregory", timeZone: "America/New_York", era: "short" })
      .formatToParts(date).find(part => part.type === "era")!.value;
    expect(formatStudioDate(instant, "America/New_York")).toContain(expectedEra);
    const parts = formatStudioDateParts(date, "America/New_York");
    expect(parts.date).toContain(expectedEra);
    expect(parts.dateTime).toContain(expectedEra);
    expect(parts.time).toContain("UTC-04:56:02");
  });
  it.each([
    ["0001-01-01T00:00:00Z", "America/New_York"],
    ["9999-12-31T23:59:59Z", "Pacific/Kiritimati"]
  ])("refuses an unrepresentable selected-zone editable year for %s in %s", (instant, zone) => {
    expect(() => studioLocalDateTime(instant, zone)).toThrow(/years 0001 and 9999/);
    expect(studioLocalDateTime(instant, "UTC")).toBe(instant.replace(/Z$/, ""));
  });
  it.each([
    ["0001-01-01T00:00:00Z", "America/New_York", "2026-07-15T12:30-04:00"],
    ["9999-12-31T23:59:59Z", "Pacific/Kiritimati", "2026-07-15T12:30+14:00"]
  ])("accepts a valid replacement for an original unrepresentable wall date %s", (original, zone, expected) => {
    expect(localDateTimeToIso("2026-07-15T12:30", zone, original)).toBe(expected);
  });
  it.each(["UTC", "America/New_York"])("ignores a zoneless original hint when the browser zone is %s", browserZone => {
    vi.stubEnv("TZ", browserZone);
    try {
      expect(localDateTimeToIso("2026-10-25T02:30:00", "Europe/Amsterdam", "2026-10-25T01:30:00"))
        .toBe("2026-10-25T02:30:00+02:00");
    } finally { vi.unstubAllEnvs(); }
  });
});

describe("Studio time zone preference", () => {
  it("ignores an invalid stored value, keeps a choice and returns to the browser zone", () => {
    localStorage.setItem(studioTimeZoneStorageKey, "bad zone");
    expect(getStudioTimeZonePreference()).toBe("browser");
    expect(isStudioTimeZone("+01:00")).toBe(false);
    setStudioTimeZonePreference("Europe/Amsterdam");
    expect(getStudioTimeZonePreference()).toBe("Europe/Amsterdam");
    setStudioTimeZonePreference("browser");
    expect(getStudioTimeZonePreference()).toBe("browser");
  });
  it("updates a mounted view without replacing its unsaved input", () => {
    const host = document.createElement("div"); document.body.append(host); const root = createRoot(host);
    function Probe() { useStudioTimeZone(); return <><input defaultValue="unsaved" /><time>{formatStudioDate("2026-07-15T12:30:00Z")}</time></>; }
    try {
      flushSync(() => { setStudioTimeZonePreference("UTC"); root.render(<Probe />); });
      const input = host.querySelector("input")!; input.value = "my unsaved edit";
      flushSync(() => setStudioTimeZonePreference("Europe/Amsterdam"));
      expect(host.querySelector("time")!.textContent).toContain("UTC+02:00");
      expect(host.querySelector("input")).toBe(input); expect(input.value).toBe("my unsaved edit");
      localStorage.setItem(studioTimeZoneStorageKey, "UTC");
      flushSync(() => window.dispatchEvent(new StorageEvent("storage", { key: studioTimeZoneStorageKey, storageArea: localStorage })));
      expect(host.querySelector("time")!.textContent).toContain("UTC+00:00");
    } finally { flushSync(() => root.unmount()); host.remove(); }
  });
  it("keeps the session choice during storage failure and unrelated storage events", () => {
    localStorage.setItem(studioTimeZoneStorageKey, "Europe/Amsterdam");
    const host = document.createElement("div"); const root = createRoot(host);
    function Probe() { return <span>{useStudioTimeZone()}</span>; }
    try {
      flushSync(() => root.render(<Probe />));
      vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new Error("quota"); });
      flushSync(() => setStudioTimeZonePreference("UTC"));
      flushSync(() => window.dispatchEvent(new StorageEvent("storage", { key: "elsa-studio-theme-mode", storageArea: localStorage })));
      expect(host.textContent).toBe("UTC"); expect(getStudioTimeZonePreference()).toBe("UTC");
    } finally { flushSync(() => root.unmount()); host.remove(); }
  });
});
