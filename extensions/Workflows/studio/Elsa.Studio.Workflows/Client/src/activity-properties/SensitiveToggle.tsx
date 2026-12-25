import { Lock, LockOpen } from "lucide-react";
import { StudioButton } from "@elsa-workflows/studio-ui";

/** An authored input or output capture. `argumentExtras` holds the ArgumentState fields that have no editor of their own. */
interface AuthoredArgument {
  argumentExtras?: Record<string, unknown>;
}

function isMarkedSensitive(argument: AuthoredArgument) {
  return argument.argumentExtras?.isSensitive === true;
}

function withSensitivity<T extends AuthoredArgument>(argument: T, sensitive: boolean): T {
  // Unmarked is the absence of a choice: `false` would ask to lift a mark that the activity itself declares.
  const { isSensitive: _previous, ...rest } = argument.argumentExtras ?? {};
  void _previous;
  return { ...argument, argumentExtras: sensitive ? { ...rest, isSensitive: true } : rest };
}

/** Marks one step input or output as sensitive, so that a run never records its value. */
export function SensitiveToggle<T extends AuthoredArgument>({ label, argument, disabled = false, onChange }: {
  label: string;
  argument: T;
  disabled?: boolean;
  onChange(next: T): void;
}) {
  const sensitive = isMarkedSensitive(argument);
  return (
    <StudioButton
      type="button"
      className={sensitive ? "wf-sensitive-toggle authored" : "wf-sensitive-toggle"}
      aria-label={`${label} is sensitive`}
      title={sensitive ? "Sensitive: runs never record this value" : "Mark as sensitive, so that runs never record this value"}
      aria-pressed={sensitive}
      disabled={disabled}
      onClick={() => onChange(withSensitivity(argument, !sensitive))}
    >
      {sensitive ? <><Lock size={13} aria-hidden="true" />Sensitive</> : <LockOpen size={13} aria-hidden="true" />}
    </StudioButton>
  );
}
