import React, { useRef } from "react";
import * as Dialog from "@radix-ui/react-dialog";
import { X } from "lucide-react";
import { StudioIconButton } from "../forms/Button";

export interface StudioDialogProps {
  open: boolean;
  onClose(): void;
  title: React.ReactNode;
  id?: string;
  role?: "dialog" | "alertdialog";
  noValidate?: boolean;
  closeLabel?: string;
  description?: React.ReactNode;
  children?: React.ReactNode;
  footer?: React.ReactNode;
  /** `wide` fits a form in columns, a table or a review. The default fits a question or a short form. */
  size?: "default" | "wide";
  className?: string;
  onSubmit?: React.FormEventHandler<HTMLFormElement>;
  initialFocusRef?: React.RefObject<HTMLElement | null>;
  dismissDisabled?: boolean;
  dismissOnOutsideClick?: boolean;
  /** Retain a dialog name when a legacy caller only supplies a visible message. */
  hideTitle?: boolean;
  hideCloseButton?: boolean;
  onEscapeKeyDown?: (event: KeyboardEvent) => void;
  /** Prevent default to handle close focus instead of returning to the opener. */
  onCloseAutoFocus?: (event: Event) => void;
}

export function StudioDialog({
  open,
  onClose,
  title,
  id,
  role = "dialog",
  noValidate,
  closeLabel = "Close dialog",
  description,
  children,
  footer,
  size = "default",
  className,
  onSubmit,
  initialFocusRef,
  dismissDisabled = false,
  dismissOnOutsideClick = true,
  hideTitle = false,
  hideCloseButton = false,
  onEscapeKeyDown,
  onCloseAutoFocus
}: StudioDialogProps) {
  const opener = useRef<HTMLElement | null>(null);
  const overlay = useRef<HTMLDivElement>(null);
  const contentRef = useRef<HTMLDivElement>(null);
  const hasDescription = description != null && description !== false;
  const closeButton = !hideCloseButton ? (
    <Dialog.Close asChild>
      <StudioIconButton className="studio-dialog-close" variant="ghost" aria-label={closeLabel} title={closeLabel} disabled={dismissDisabled}>
        <X size={16} aria-hidden="true" />
      </StudioIconButton>
    </Dialog.Close>
  ) : null;
  const content = <>
    {hideTitle ? (
      <>
        <Dialog.Title className="studio-dialog-sr-only">{title}</Dialog.Title>
        {closeButton}
      </>
    ) : (
      <header className="studio-dialog-header">
        <Dialog.Title className="studio-dialog-title">{title}</Dialog.Title>
        {closeButton}
      </header>
    )}
    {hasDescription ? <Dialog.Description className="studio-dialog-message">{description}</Dialog.Description> : null}
    {children}
    {footer}
  </>;

  return (
    <Dialog.Root open={open} onOpenChange={next => { if (!next && !dismissDisabled) onClose(); }}>
      <Dialog.Portal>
        <Dialog.Overlay ref={overlay} className="studio-dialog-overlay" />
        <Dialog.Content
          asChild
          ref={contentRef}
          {...(id ? { id } : {})}
          className={className ? `studio-dialog ${className}` : "studio-dialog"}
          data-size={size}
          role={role}
          aria-modal="true"
          data-has-close={!hideCloseButton || undefined}
          {...(!hasDescription ? { "aria-describedby": undefined } : {})}
          onEscapeKeyDown={event => {
            // An open menu in the dialog closes first.
            if (dismissDisabled || contentRef.current?.querySelector(".studio-anchored-popover")) event.preventDefault();
            else onEscapeKeyDown?.(event);
          }}
          onPointerDownOutside={event => {
            // A click in a question above this dialog arrives here after the question closed, as a click outside.
            if (dismissDisabled || !dismissOnOutsideClick || event.detail.originalEvent.target !== overlay.current) event.preventDefault();
          }}
          onOpenAutoFocus={event => {
            opener.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
            const initial = initialFocusRef?.current;
            if (initial && !initial.matches(":disabled")) {
              initial.focus();
              if (document.activeElement === initial) event.preventDefault();
            }
          }}
          onCloseAutoFocus={event => {
            const target = opener.current;
            opener.current = null;
            onCloseAutoFocus?.(event);
            if (event.defaultPrevented) return;
            event.preventDefault();
            if (document.activeElement === document.body && target?.isConnected) target.focus();
          }}
        >
          {onSubmit ? <form noValidate={noValidate} onSubmit={onSubmit}>{content}</form> : <div>{content}</div>}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
