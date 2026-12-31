import { lazyComponent, preloadWhenIdle, type LazyComponent, type Preloadable } from "@elsa-workflows/studio-sdk";
import { Suspense, useEffect, useMemo, useRef, useState, type ComponentType } from "react";
import { FallbackCodeEditor } from "./engines/FallbackCodeEditor";
import {
  getStudioCodeEditorSession,
  isStudioCodeEditorSessionRevoked,
  subscribeToStudioCodeEditorSessionRevocation
} from "./sessions/studioCodeEditorSessions";
import type { StudioCodeDiagnostic, StudioCodeEditorEngineProps, StudioCodeEditorLoader, StudioCodeEditorProps, StudioCodeLanguageAdapter } from "./types";

// One per loader, so that only the first editor waits for the code.
const richEditors = new WeakMap<StudioCodeEditorLoader, LazyComponent<ComponentType<StudioCodeEditorEngineProps>>>();

function richEditorFor(loadEditor: StudioCodeEditorLoader) {
  const existing = richEditors.get(loadEditor);
  if (existing) return existing;
  const editor = lazyComponent(() => loadEditor().catch(error => {
    // React remembers a failed load, so the next editor needs a new component to try again.
    richEditors.delete(loadEditor);
    throw error;
  }));
  richEditors.set(loadEditor, editor);
  return editor;
}

/** The code of a language's editor, for `preloadWhenIdle` on a screen that opens the editor later. */
export function studioCodeEditorCode({ loadEditor }: StudioCodeLanguageAdapter): Preloadable {
  return loadEditor ? richEditorFor(loadEditor) : { preload: async () => {} };
}

let activeCompactSession: string | undefined;
const compactEditorSubscribers = new Set<(activeSession: string | undefined) => void>();

function activateCompactSession(session: string) {
  if (activeCompactSession === session) return;
  activeCompactSession = session;
  compactEditorSubscribers.forEach(notify => notify(session));
}

function releaseCompactSession(session: string) {
  if (activeCompactSession !== session) return;
  activeCompactSession = undefined;
  compactEditorSubscribers.forEach(notify => notify(undefined));
}

function subscribeToCompactSessions(notify: (activeSession: string | undefined) => void) {
  compactEditorSubscribers.add(notify);
  return () => {
    compactEditorSubscribers.delete(notify);
  };
}

export function StudioCodeEditor({
  document,
  documentEditing,
  actions,
  profile = "expanded",
  sessionKey,
  session: suppliedSession,
  diagnostics = [],
  completions,
  completionProvider,
  hoverProvider,
  signatureProvider,
  readOnly = false,
  focusOnMount,
  theme = "studio",
  minHeight = "220px",
  ariaLabel,
  status,
  escapeDescription,
  languageAdapter,
  onChange,
  onFocus,
  onBlur,
  onExpand,
  onNewline
}: StudioCodeEditorProps) {
  const editingInteraction = useRef(false);
  editingInteraction.current = documentEditing?.interactionActive === true;
  const [compactActive, setCompactActive] = useState(profile === "expanded");
  const compactSession = sessionKey ?? document.uri;
  const [authorizationRevoked, setAuthorizationRevoked] = useState(
    () => isStudioCodeEditorSessionRevoked(compactSession)
  );
  const [authorizationGeneration, setAuthorizationGeneration] = useState(0);
  useEffect(
    () => subscribeToStudioCodeEditorSessionRevocation(scope => {
      if (!scope || compactSession.startsWith(`${scope}\u001f`)) setAuthorizationRevoked(true);
    }),
    [compactSession]
  );
  useEffect(() => {
    setAuthorizationRevoked(isStudioCodeEditorSessionRevoked(compactSession));
  }, [compactSession]);
  useEffect(() => {
    const restoreAuthorization = (event: Event) => {
      const scope = (event as CustomEvent<{ scope?: unknown }>).detail?.scope;
      if (typeof scope !== "string" || compactSession.startsWith(`${scope}\u001f`)) {
        setAuthorizationRevoked(false);
        setAuthorizationGeneration(generation => generation + 1);
      }
    };
    window.addEventListener("elsa:expression-tooling-authorization-restored", restoreAuthorization);
    return () => window.removeEventListener("elsa:expression-tooling-authorization-restored", restoreAuthorization);
  }, [compactSession]);
  useEffect(() => {
    if (profile !== "compact") return;
    return subscribeToCompactSessions(activeSession => setCompactActive(activeSession === compactSession));
  }, [compactSession, profile]);
  useEffect(() => () => releaseCompactSession(compactSession), [compactSession]);
  const visibleDiagnostics = diagnostics.filter(diagnostic => !diagnostic.uri || diagnostic.uri === document.uri);
  const languageLabel = languageAdapter?.displayName ?? document.language;
  const loadEditor = languageAdapter?.loadEditor;
  const RichCodeEditor = loadEditor ? richEditorFor(loadEditor) : null;
  useEffect(() => { if (RichCodeEditor) preloadWhenIdle(RichCodeEditor); }, [RichCodeEditor]);
  const session = suppliedSession ?? getStudioCodeEditorSession(sessionKey ?? document.uri);
  const isCompactPreview = profile === "compact" && !compactActive && !editingInteraction.current;
  const fallbackSelection = useMemo<NonNullable<StudioCodeEditorEngineProps["fallbackSelection"]>>(
    () => ({ current: null }),
    [session, document.uri, document.language, profile, RichCodeEditor, isCompactPreview, authorizationRevoked, authorizationGeneration]
  );
  const engineProps: StudioCodeEditorEngineProps = {
    document,
    documentEditing,
    profile,
    session,
    fallbackSelection: RichCodeEditor ? fallbackSelection : undefined,
    readOnly,
    theme,
    minHeight,
    ariaLabel,
    autoFocus: profile === "compact" || focusOnMount === true,
    diagnostics: visibleDiagnostics,
    completions,
    completionProvider,
    hoverProvider,
    signatureProvider,
    onChange,
    onFocus: () => {
      if (profile === "compact") activateCompactSession(compactSession);
      onFocus?.();
    },
    onBlur: () => {
      onBlur?.();
      if (profile === "compact" && !documentEditing) releaseCompactSession(compactSession);
    },
    onExpand,
    onNewline
  };
  const isMultilinePreview = isCompactPreview && document.value.includes("\n");
  const activatePreview = () => {
    if (isMultilinePreview && onExpand) {
      onExpand();
      return;
    }
    activateCompactSession(compactSession);
  };

  return (
    <section
      className={`studio-code-editor studio-code-editor-${profile}`}
      data-studio-code-editor="true"
      data-language={document.language}
      data-profile={profile}
      data-theme={theme}
      data-readonly={readOnly}
      onBlurCapture={event => {
        if (profile !== "compact") return;
        // CodeMirror may hand focus directly to another compact preview while its lazy editor is
        // resolving. Observe the section boundary as well as the engine callback so a blurred
        // compact editor always returns to its lightweight preview.
        const editorElement = event.currentTarget;
        queueMicrotask(() => {
          if (!editingInteraction.current && !editorElement.contains(globalThis.document.activeElement)) releaseCompactSession(compactSession);
        });
      }}
    >
      {profile === "expanded" && !authorizationRevoked ? (
        <div className="studio-code-editor-header">
          <span>{languageLabel}</span>
          <code>{document.uri}</code>
        </div>
      ) : null}
      {profile === "expanded" && !authorizationRevoked && actions ? <div className="studio-code-editor-actions">{actions}</div> : null}
      {authorizationRevoked ? (
        <div className="studio-code-editor-status" role="status">
          Expression source is hidden because the authorization session changed.
        </div>
      ) : isCompactPreview ? (
        // eslint-disable-next-line elsa/use-studio-components -- Looks like the field that it opens.
        <button
          type="button"
          className="studio-code-editor-preview"
          aria-label={`${ariaLabel}. Activate to edit.`}
          onClick={activatePreview}
          onFocus={() => {
            if (!isMultilinePreview) activateCompactSession(compactSession);
          }}
        >
          {document.value ? <code>{document.value}</code> : <span className="studio-code-editor-placeholder">Write an expression</span>}
        </button>
      ) : RichCodeEditor ? (
        <Suspense fallback={<FallbackCodeEditor {...engineProps} />}>
          <RichCodeEditor {...engineProps} />
        </Suspense>
      ) : (
        <FallbackCodeEditor {...engineProps} />
      )}
      {profile === "compact" && !authorizationRevoked && actions ? <div className="studio-code-editor-actions">{actions}</div> : null}
      {!authorizationRevoked && status ? <div className="studio-code-editor-status" role="status" aria-live="polite">{status}</div> : null}
      {!authorizationRevoked ? <div className="studio-code-editor-escape" aria-live="polite">
        {escapeDescription ?? defaultEscapeDescription(profile)}
      </div> : null}
      {!authorizationRevoked ? <StudioCodeDiagnostics diagnostics={visibleDiagnostics} profile={profile} /> : null}
    </section>
  );
}

function StudioCodeDiagnostics({ diagnostics, profile }: { diagnostics: StudioCodeDiagnostic[]; profile: "compact" | "expanded" }) {
  if (diagnostics.length === 0) return null;
  const visible = profile === "compact" ? [highestPriorityDiagnostic(diagnostics)] : diagnostics;

  return (
    <div className="studio-code-editor-diagnostics" role="status" aria-live="polite">
      {visible.map((diagnostic, index) => {
        const severity = diagnostic.severity ?? "info";
        const location = formatLocation(diagnostic);
        return (
          <p
            className={`studio-code-editor-diagnostic ${severity}`}
            key={`${diagnostic.uri ?? "document"}-${diagnostic.code ?? "diagnostic"}-${index}`}
          >
            {diagnostic.code ? <span>{diagnostic.code}</span> : null}
            {location ? <small>{location}</small> : null}
            {diagnostic.message}
          </p>
        );
      })}
    </div>
  );
}

function highestPriorityDiagnostic(diagnostics: StudioCodeDiagnostic[]) {
  return [...diagnostics].sort((left, right) => severityRank(right.severity) - severityRank(left.severity))[0]!;
}

function severityRank(severity: StudioCodeDiagnostic["severity"]) {
  return severity === "error" ? 3 : severity === "warning" ? 2 : 1;
}

function defaultEscapeDescription(profile: "compact" | "expanded") {
  return profile === "compact"
    ? "Tab indents. Control Shift H shows hover help. Press Escape or Control M, then Tab, to move focus out. Enter expands when a completion is not selected."
    : "Tab indents. Control Shift H shows hover help. Press Escape or Control M, then Tab, to move focus out of the editor.";
}

function formatLocation(diagnostic: StudioCodeDiagnostic) {
  if (!diagnostic.startLineNumber) return null;
  return diagnostic.startColumn
    ? `${diagnostic.startLineNumber}:${diagnostic.startColumn}`
    : String(diagnostic.startLineNumber);
}
