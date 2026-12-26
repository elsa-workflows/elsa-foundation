import { Lock } from "lucide-react";
import type { OverflowMenuItem } from "@elsa-workflows/studio-ui";

/** An authored input or output capture. `argumentExtras` holds the ArgumentState fields that have no editor of their own. */
interface AuthoredArgument {
  argumentExtras?: Record<string, unknown>;
}

function isMarkedSensitive(argument: AuthoredArgument | null) {
  return argument?.argumentExtras?.isSensitive === true;
}

function withSensitivity<T extends AuthoredArgument>(argument: T, sensitive: boolean): T {
  // Unmarked is the absence of a choice: `false` would ask to lift a mark that the activity itself declares.
  const { isSensitive: _previous, ...rest } = argument.argumentExtras ?? {};
  void _previous;
  return { ...argument, argumentExtras: sensitive ? { ...rest, isSensitive: true } : rest };
}

/** Marks one step input or output as sensitive, so that a run never records its value. */
export function sensitivityMenuItem<T extends AuthoredArgument>(argument: T, disabled: boolean, onChange: (next: T) => void): OverflowMenuItem {
  const sensitive = isMarkedSensitive(argument);
  return {
    id: "sensitive",
    label: sensitive ? "Remove the sensitive mark" : "Mark as sensitive",
    description: sensitive ? "Runs can record this value again" : "Runs never record this value",
    disabled,
    onSelect: () => onChange(withSensitivity(argument, !sensitive))
  };
}

export function SensitiveBadge({ argument }: { argument: AuthoredArgument | null }) {
  return isMarkedSensitive(argument)
    ? <span className="wf-sensitive-badge" title="Runs never record this value"><Lock size={11} aria-hidden="true" />Sensitive</span>
    : null;
}
