/**
 * An authored member (a variable, a workflow input or output, an activity-definition contract member) accepts null
 * whatever its type. An input of a .NET activity carries its own nullability in `supportsNull`, and that wins.
 */
export function typeAllowsNull(type: { alias: string; collectionKind: string; supportsNull?: boolean },
  _capabilities: readonly { alias: string; supportsNull?: boolean }[] = []): boolean {
  return type.supportsNull ?? true;
}
