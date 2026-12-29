import React, { useId, useRef, useState } from "react";
import { flushSync } from "react-dom";
import * as DropdownMenu from "@radix-ui/react-dropdown-menu";
import { Check, LogOut, SunMoon } from "lucide-react";
import { useAuthContext } from "@elsa-workflows/studio-sdk";
import { appearanceModeLabels, appearanceModes, setAppearanceMode, useAppearanceMode, type AppearanceMode } from "../appearance";
import { dialogs } from "../dialogs";
import "./UserMenu.css";

function initials(name: string) {
  return name.split(/[\s._@-]+/).filter(Boolean).slice(0, 2).map(part => Array.from(part)[0].toUpperCase()).join("");
}

/**
 * Asks every screen, also those in background workspace tabs, whether closing the browser would lose work. The browser
 * itself doesn't ask on sign-out: Studio removes the screens before it opens the login page.
 */
function hasUnsavedWork() {
  return !window.dispatchEvent(new Event("beforeunload", { cancelable: true }));
}

/**
 * The appearance of Studio, and the signed-in user's name with a Sign out action (ADR 0085 D7). Sign-out ends the
 * backend session; the anonymous session it leaves behind sends RequireAuth to the provider's challenge, the
 * backend-owned login page. Without an authenticated session, such as with sign-in off, only the appearance is left.
 */
export function UserMenu() {
  const auth = useAuthContext();
  const trigger = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  const [signingOut, setSigningOut] = useState(false);
  const [failed, setFailed] = useState(false);
  const appearance = useAppearanceMode();
  const appearanceLabelId = useId();
  const account = auth?.session.status === "authenticated" ? auth : null;
  const name = account ? account.session.displayName || account.session.subject || "Signed-in user" : null;
  const label = name ? `Account: ${name}` : "Appearance";

  const signOut = async () => {
    if (hasUnsavedWork()) {
      // The open menu would block the question, and the question returns the focus to where it was when it opened.
      flushSync(() => setOpen(false));
      trigger.current?.focus();
      if (!await dialogs.confirm({
        title: "Discard unsaved changes?", message: "Your unsaved changes will be lost when you sign out.",
        confirmLabel: "Discard changes", cancelLabel: "Keep editing", tone: "danger"
      })) return;
      setOpen(true);
    }
    setSigningOut(true);
    setFailed(false);
    try {
      await auth?.logout();
    } catch (error) {
      console.error("Sign-out failed.", error);
      setFailed(true);
      setSigningOut(false);
    }
  };

  return (
    <div className="user-menu">
      <DropdownMenu.Root open={open} onOpenChange={setOpen}>
        <DropdownMenu.Trigger asChild>
          <button ref={trigger} type="button" className="user-menu-button" aria-label={label} title={name ?? label}>
            {name ? <span aria-hidden="true">{initials(name)}</span> : <SunMoon size={16} aria-hidden="true" />}
          </button>
        </DropdownMenu.Trigger>
        <DropdownMenu.Portal>
          <DropdownMenu.Content className="user-menu-content" align="end" sideOffset={8} collisionPadding={8}>
            {account ? <>
              <DropdownMenu.Label className="user-menu-label">
                <span className="user-menu-label-caption">Signed in as</span>
                <span className="user-menu-label-name">{name}</span>
              </DropdownMenu.Label>
              <DropdownMenu.Separator className="user-menu-separator" />
            </> : null}
            <DropdownMenu.RadioGroup aria-labelledby={appearanceLabelId} value={appearance} onValueChange={mode => setAppearanceMode(mode as AppearanceMode)}>
              <DropdownMenu.Label id={appearanceLabelId} className="user-menu-label user-menu-label-caption">Appearance</DropdownMenu.Label>
              {appearanceModes.map(mode => (
                // Stay open, so the modes can be compared.
                <DropdownMenu.RadioItem key={mode} className="user-menu-item" value={mode} onSelect={event => event.preventDefault()}>
                  <span className="user-menu-check"><DropdownMenu.ItemIndicator asChild><Check size={16} aria-hidden="true" /></DropdownMenu.ItemIndicator></span>
                  <span>{appearanceModeLabels[mode]}</span>
                </DropdownMenu.RadioItem>
              ))}
            </DropdownMenu.RadioGroup>
            {account ? <>
              <DropdownMenu.Separator className="user-menu-separator" />
              <DropdownMenu.Item
                className="user-menu-item"
                disabled={signingOut}
                // Stay open while the request runs so a failure can be reported in place.
                onSelect={event => {
                  event.preventDefault();
                  void signOut();
                }}
              >
                <LogOut size={16} aria-hidden="true" />
                <span>{signingOut ? "Signing out…" : "Sign out"}</span>
              </DropdownMenu.Item>
              {failed ? <p className="user-menu-error" role="alert">Sign-out failed. Try again.</p> : null}
            </> : null}
          </DropdownMenu.Content>
        </DropdownMenu.Portal>
      </DropdownMenu.Root>
    </div>
  );
}
