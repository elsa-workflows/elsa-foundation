/** An authored member always accepts null (ADR 0045). Only a pinned .NET contract input can refuse it. */
export function typeAllowsNull(type: { supportsNull?: boolean }): boolean {
  return type.supportsNull ?? true;
}
