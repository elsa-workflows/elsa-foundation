import React, { useRef, useState } from "react";
import { flushSync } from "react-dom";
import * as DropdownMenu from "@radix-ui/react-dropdown-menu";
import { LogOut } from "lucide-react";
import { useAuthContext } from "@elsa-workflows/studio-sdk";
import { dialogs } from "../dialogs";
import "./ShellMenu.css";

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
 * The signed-in user's name with a Sign out action (ADR 0085 D7). Sign-out ends the backend session; the anonymous
 * session it leaves behind sends RequireAuth to the provider's challenge, the backend-owned login page. Without an
 * authenticated session, such as with sign-in off, there is no menu.
 */
export function UserMenu() {
  const auth = useAuthContext();
  const trigger = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  const [signingOut, setSigningOut] = useState(false);
  const [failed, setFailed] = useState(false);
  if (auth?.session.status !== "authenticated") return null;
  const name = auth.session.displayName || auth.session.subject || "Signed-in user";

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
      await auth.logout();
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
          <button ref={trigger} type="button" className="user-menu-button" aria-label={`Account: ${name}`} title={name}>
            <span aria-hidden="true">{initials(name)}</span>
          </button>
        </DropdownMenu.Trigger>
        <DropdownMenu.Portal>
          <DropdownMenu.Content className="shell-menu-content" align="end" sideOffset={8} collisionPadding={8}>
            <DropdownMenu.Label className="shell-menu-label">
              <span className="shell-menu-label-caption">Signed in as</span>
              <span className="shell-menu-label-name">{name}</span>
            </DropdownMenu.Label>
            <DropdownMenu.Separator className="shell-menu-separator" />
            <DropdownMenu.Item
              className="shell-menu-item"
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
            {failed ? <p className="shell-menu-error" role="alert">Sign-out failed. Try again.</p> : null}
          </DropdownMenu.Content>
        </DropdownMenu.Portal>
      </DropdownMenu.Root>
    </div>
  );
}
