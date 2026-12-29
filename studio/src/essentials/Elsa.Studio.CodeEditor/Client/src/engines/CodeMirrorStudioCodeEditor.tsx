import { acceptCompletion, closeCompletion, completionKeymap, completionStatus, startCompletion } from "@codemirror/autocomplete";
import {
  defaultKeymap,
  history,
  historyKeymap,
  isolateHistory,
  indentLess,
  indentMore,
  insertNewlineAndIndent,
  temporarilySetTabFocusMode,
  toggleTabFocusMode
} from "@codemirror/commands";
import { bracketMatching, ensureSyntaxTree, HighlightStyle, foldGutter, indentOnInput, syntaxHighlighting, syntaxTree } from "@codemirror/language";
import { tags } from "@lezer/highlight";
import { Compartment, EditorSelection, EditorState, Prec, Transaction } from "@codemirror/state";
import { EditorView, type ViewUpdate, highlightActiveLine, highlightActiveLineGutter, keymap, lineNumbers, type KeyBinding } from "@codemirror/view";
import { useEffect, useRef, useLayoutEffect } from "react";
import { applyCodeMirrorDiagnostics } from "./codeMirrorDiagnostics";
import { markCodeEditorReady } from "./markCodeEditorReady";
import {
  cancelCodeMirrorIntelligence,
  cancelPendingCodeMirrorCompletion,
  clearCodeMirrorCompletionMessage,
  createCodeMirrorCodeIntelligenceExtensions,
  dismissCodeMirrorIntelligence,
  requestCodeMirrorKeyboardHover
} from "./codeMirrorCodeIntelligence";
import { loadCodeMirrorLanguageExtensions } from "./codeMirrorLanguages";
import {
  getStudioCodeEditorSessionEntry,
  setStudioCodeEditorSessionEntry,
  subscribeToStudioCodeEditorSessionRevocation
} from "../sessions/studioCodeEditorSessions";
import type { StudioCodeDiagnostic, StudioCodeEditorController, StudioCodeEditorEngineProps, StudioCodeEditorSnapshot, StudioCodeEditorSelection, StudioCodeEditorBookmark } from "../types";
import { ownerHistoryValue, ownerHistoryInversion, ownerValueKey, setOwnerHistoryValue, snapshotOwnerValue } from "./codeMirrorDocumentEditing";

const studioHighlightStyle = HighlightStyle.define([
  { tag: tags.string, color: "var(--studio-success-fg)" },
  { tag: [tags.number, tags.bool, tags.null], color: "var(--studio-warning-fg)" },
  { tag: [tags.keyword, tags.propertyName, tags.tagName, tags.attributeName], color: "var(--studio-accent)" },
  { tag: tags.comment, color: "var(--studio-text-muted)", fontStyle: "italic" }
]);

interface CodeMirrorSessionEntry {
  state: EditorState;
  runtime: CodeMirrorRuntime;
  presentation: Compartment;
  editability: Compartment;
  language: Compartment;
  revision: number;
  editingEnabled: boolean;
  pendingSelection?: { source: string; key: string; selection: StudioCodeEditorSelection };
}

const localSyntaxDiagnosticIdleDelayMs = 900;

interface CodeMirrorRuntime {
  props: StudioCodeEditorEngineProps;
  lastEmittedValue?: string;
  explicitCompletion?: boolean;
  recentJavaScriptInput?: boolean;
  tabEscapeArmed?: boolean;
  localSyntaxTimer?: ReturnType<typeof setTimeout>;
  showLocalSyntaxDiagnostics?: boolean;
}

// Compact fields are mutually exclusive. Parking the outgoing view until React mounts the incoming
// compact field lets us reparent one CodeMirror DOM tree instead of rebuilding an engine on every
// field switch. A microtask disposal still releases it when focus truly leaves the compact surface.
let parkedCompactView: { view: EditorView; disposeTimer: ReturnType<typeof setTimeout> } | undefined;
const activeCodeMirrorViews = new Set<EditorView>();
const viewRuntimes = new WeakMap<EditorView, CodeMirrorRuntime>();
let authorizationGeneration = 0;

subscribeToStudioCodeEditorSessionRevocation(() => {
  authorizationGeneration++;
  destroyParkedCompactView();
  for (const view of activeCodeMirrorViews) {
    activeCodeMirrorViews.delete(view);
    destroyCodeMirrorView(view);
  }
});

export function CodeMirrorStudioCodeEditor(props: StudioCodeEditorEngineProps) {
  const containerRef = useRef<HTMLDivElement>(null);
  const viewRef = useRef<EditorView | undefined>(undefined);
  const entryRef = useRef<CodeMirrorSessionEntry | undefined>(undefined);
  const controllerRef = useRef<ReturnType<typeof createEditingController> | undefined>(undefined);
  // The providers a mounted view was built with. The provider effect reacts only to a change from these.
  const mountedProvidersRef = useRef<unknown[] | undefined>(undefined);
  const providersRef = useRef<unknown[]>([]);
  providersRef.current = [props.completionProvider, props.completions, props.hoverProvider, props.signatureProvider];

  const entry = resolveEntry(props);
  entry.runtime.props = props;
  entryRef.current = entry;
  // These props describe the entry at this revision. A local edit after this render makes them older than the view.
  const renderedRevision = entry.revision;

  // Layout timing: the view mounts and takes focus in the same commit that removes a focused loading fallback, so no
  // keystroke can land on the page in between (#5886).
  useLayoutEffect(() => {
    const container = containerRef.current;
    if (!container) return;
    const root = container.closest("[data-studio-code-editor]");
    const mountedAuthorizationGeneration = authorizationGeneration;

    const view = claimCompactView(entry, props.profile, container)
      ?? new EditorView({ state: entry.state, parent: container, dispatchTransactions: dispatchRevealingInsertions });
    const handoff = props.fallbackSelection;
    const fallback = handoff?.current;
    if (handoff) handoff.current = null;
    if (fallback && fallback.source === view.state.doc.toString()) {
      view.dispatch({ selection: fallback.selection });
    }
    activeCodeMirrorViews.add(view);
    viewRuntimes.set(view, entry.runtime);
    viewRef.current = view;
    container.dataset.studioCodeEditorSurface = "codemirror";
    markCodeEditorReady(container, true);
    view.dispatch({
      effects: entry.presentation.reconfigure(presentationExtensions(props.profile))
    });
    if (props.autoFocus) view.focus();
    mountedProvidersRef.current = providersRef.current;
    if (view.hasFocus) keepCaretInEditorView(view);
    const generation = authorizationGeneration;
    const controller = createEditingController(view, entry, generation);
    controllerRef.current = controller;
    applyDiagnostics(view, entry.runtime.props.diagnostics, entry.runtime);
    void loadLanguageSupport(view, props.document.language, entry);

    return () => {
      controllerRef.current = undefined;
      markCodeEditorReady(root instanceof HTMLElement ? root : container, false);
      clearLocalSyntaxTimer(entry.runtime);
      entry.runtime.showLocalSyntaxDiagnostics = true;
      entry.runtime.explicitCompletion = false;
      entry.runtime.recentJavaScriptInput = false;
      entry.runtime.tabEscapeArmed = false;
      entry.state = view.state;
      setStudioCodeEditorSessionEntry(props.session, props.document.uri, entry);
      if (activeCodeMirrorViews.delete(view)) {
        if (props.profile === "compact" && mountedAuthorizationGeneration === authorizationGeneration) {
          parkCompactView(view);
        } else {
          destroyCodeMirrorView(view);
        }
      }
      viewRef.current = undefined;
    };
  // A session survives profile remounts. A changed URI/session intentionally mounts a new view.
  }, [entry, props.autoFocus, props.document.language, props.document.uri, props.fallbackSelection, props.profile, props.session]);

  const registerController = props.documentEditing?.onController;
  useEffect(() => {
    registerController?.(controllerRef.current ?? null);
    return () => registerController?.(null);
  }, [entry, props.profile, registerController]);

  useEffect(() => {
    const view = viewRef.current;
    const current = entryRef.current;
    if (!view || !current) return;
    const latest = current.runtime.props;
    // The editor changed its document or owner value after this render, for example by a keyboard Redo
    // before this effect ran. The owner has not seen that change yet, so these props are stale; the
    // render that follows the change carries it.
    if (current.revision !== renderedRevision) {
      applyDiagnostics(view, latest.diagnostics, current.runtime);
      return;
    }

    if (current.editingEnabled !== !!latest.documentEditing || latest.documentEditing && (ownerValueKey(latest.documentEditing.historyValue) !== ownerValueKey(view.state.field(ownerHistoryValue, false)) ||
        latest.document.value !== view.state.doc.toString() && latest.document.value !== current.runtime.lastEmittedValue)) {
      current.revision++;
      current.state = createEntryState(latest, current);
      view.setState(current.state);
      if (view.hasFocus) keepCaretInEditorView(view);
      void loadLanguageSupport(view, latest.document.language, current);
    } else if (latest.document.value !== view.state.doc.toString() && latest.document.value !== current.runtime.lastEmittedValue) {
      clearLocalSyntaxTimer(current.runtime);
      current.runtime.showLocalSyntaxDiagnostics = true;
      view.dispatch({
        changes: { from: 0, to: view.state.doc.length, insert: latest.document.value },
        annotations: Transaction.addToHistory.of(false)
      });
    }
    applyDiagnostics(view, latest.diagnostics, current.runtime);
  }, [props.document.value, props.document.version, props.documentEditing, props.diagnostics, renderedRevision]);

  useEffect(() => {
    const view = viewRef.current;
    const current = entryRef.current;
    if (!view || !current) return;
    view.dispatch({
      effects: current.editability.reconfigure(editabilityExtensions(props.readOnly, props.ariaLabel))
    });
  }, [props.ariaLabel, props.readOnly]);

  useEffect(() => {
    const view = viewRef.current;
    const runtime = entryRef.current?.runtime;
    if (!view || !runtime) return;
    // A view just mounted with these providers: nothing to refresh, and closing here would drop a request the author
    // started in the meantime.
    const mounted = mountedProvidersRef.current, providers = providersRef.current;
    if (mounted && mounted.length === providers.length && mounted.every((provider, index) => provider === providers[index])) return;
    mountedProvidersRef.current = providers;
    const wasExplicit = runtime.explicitCompletion;
    const wasCompleting = closeCompletion(view);
    // Signature help is selection-driven. Re-dispatch the current selection when a delayed
    // authoring context replaces the initial local-only providers so the visible document can
    // immediately acquire the newly available signature.
    view.dispatch({ selection: view.state.selection });
    // Replay the shortcut after invalidating old suggestions and requests.
    if (wasExplicit && wasCompleting) startExplicitCompletion(view, runtime);
    else replayTypedMemberCompletion(view, runtime);
    // A reclaimed compact view starts at the top; a field the author scrolled keeps its position.
    if (view.hasFocus && view.scrollDOM.scrollLeft === 0 && view.scrollDOM.scrollTop === 0) keepCaretInEditorView(view);
  }, [props.completionProvider, props.completions, props.hoverProvider, props.signatureProvider]);

  return (
    <div
      ref={containerRef}
      aria-label={props.ariaLabel}
      className={`studio-code-editor-rich studio-code-editor-rich-${props.profile}`}
      data-profile={props.profile}
      data-theme={props.theme}
      style={{ minHeight: props.minHeight }}
    />
  );
}

/**
 * A refreshed state or a reclaimed compact view starts at scroll position 0, which can leave the caret of a long text
 * out of view, and CodeMirror then hides the caret's popups. Scroll only the editor's own scroller until the caret
 * shows; unlike scrollIntoView this never moves the inspector or the page the author may have scrolled.
 */
function keepCaretInEditorView(view: EditorView) {
  view.requestMeasure({
    // One pending correction per view: both refresh paths may ask in the same frame.
    key: caretInViewMeasure,
    read: current => {
      try {
        const caret = current.coordsAtPos(current.state.selection.main.head);
        if (!caret) return null;
        const box = current.scrollDOM.getBoundingClientRect(), { scrollLeft, scrollTop } = current.scrollDOM;
        // Absolute targets, so a repeated correction cannot add up.
        return {
          left: scrollLeft + distanceOutside(caret.left, caret.right, box.left, box.right),
          top: scrollTop + distanceOutside(caret.top, caret.bottom, box.top, box.bottom)
        };
      } catch {
        return null; // Environments without layout (jsdom) cannot measure; nothing to correct.
      }
    },
    write: (target, current) => {
      if (target) current.scrollDOM.scrollTo(target);
    }
  });
}

/** How far to scroll so that start to end falls between min and max, with a small margin; 0 when it already does. */
function distanceOutside(start: number, end: number, min: number, max: number) {
  const margin = 8;
  if (end > max) return end - max + margin;
  return start < min ? start - min - margin : 0;
}

const caretInViewMeasure = {};

/**
 * A data insertion, or the Redo of one, can leave the caret inside the inserted text, such as before a closing Liquid " }}".
 * CodeMirror then reveals only the caret, which can leave the end of the insertion clipped in a one-line or narrow
 * editor. Reveal the whole inserted range, preferring its end, in an update of its own: CodeMirror clips a scroll target
 * to the document before its transaction, so an appended range cannot be revealed by the transaction that inserts it.
 * That update carries no change or selection, so it adds no history step and no owner change. A Redo replays a data
 * insertion when it restores an owner value; Redo of typing keeps CodeMirror's caret scroll.
 */
function dispatchRevealingInsertions(transactions: readonly Transaction[], view: EditorView) {
  view.update(transactions);
  const last = transactions[transactions.length - 1];
  if (!last?.docChanged || !(last.isUserEvent("input.insert.data") ||
      last.isUserEvent("redo") && last.effects.some(effect => effect.is(setOwnerHistoryValue)))) return;
  const head = view.state.selection.main.head;
  let inserted: { from: number; to: number } | undefined;
  last.changes.iterChangedRanges((_fromA, _toA, from, to) => { if (head >= from && head < to) inserted = { from, to }; });
  if (inserted) view.update([view.state.update({ effects: EditorView.scrollIntoView(EditorSelection.range(inserted.from, inserted.to)) })]);
}

function claimCompactView(entry: CodeMirrorSessionEntry, profile: StudioCodeEditorEngineProps["profile"], container: HTMLElement) {
  if (profile !== "compact" || !parkedCompactView) return undefined;
  const { view, disposeTimer } = parkedCompactView;
  clearTimeout(disposeTimer);
  parkedCompactView = undefined;
  // Always install the target entry before reparenting. This replaces document, history, language
  // extensions and event handlers together, so a parked view can never expose the previous field.
  view.setState(entry.state);
  container.append(view.dom);
  return view;
}

function parkCompactView(view: EditorView) {
  if (parkedCompactView) {
    clearTimeout(parkedCompactView.disposeTimer);
    destroyCodeMirrorView(parkedCompactView.view);
  }
  // Detach instead of hiding the DOM: no unfocused field retains a mounted rich editor, while a
  // same-turn or near-immediate field activation can reuse the already initialized engine.
  view.dom.remove();
  const disposeTimer = setTimeout(() => {
    if (parkedCompactView?.view !== view) return;
    parkedCompactView = undefined;
    destroyCodeMirrorView(view);
  }, 1_000);
  parkedCompactView = { view, disposeTimer };
}

export function destroyParkedCompactView() {
  if (!parkedCompactView) return;
  clearTimeout(parkedCompactView.disposeTimer);
  destroyCodeMirrorView(parkedCompactView.view);
  parkedCompactView = undefined;
}

function destroyCodeMirrorView(view: EditorView) {
  // CodeMirror's destroy releases editor resources but intentionally leaves its DOM in place.
  // Removing it first guarantees source disappears synchronously on authorization revocation.
  const runtime = viewRuntimes.get(view);
  if (runtime) clearLocalSyntaxTimer(runtime);
  cancelCodeMirrorIntelligence(view);
  view.dom.remove();
  view.destroy();
}

function resolveEntry(props: StudioCodeEditorEngineProps): CodeMirrorSessionEntry {
  const existing = getStudioCodeEditorSessionEntry<CodeMirrorSessionEntry>(props.session, props.document.uri);
  if (existing) {
    if (props.documentEditing) {
      // Mounted views synchronize in the effect. A remounted profile adopts the current owner before mounting.
      const mounted = [...activeCodeMirrorViews].some(view => view.state === existing.state);
      if (!mounted && (existing.editingEnabled !== !!props.documentEditing || ownerValueKey(props.documentEditing.historyValue) !== ownerValueKey(existing.state.field(ownerHistoryValue, false)) ||
          props.document.value !== existing.state.doc.toString() && props.document.value !== existing.runtime.lastEmittedValue)) {
        existing.revision++;
        existing.state = createEntryState(props, existing);
      }
    } else if (props.document.value !== existing.state.doc.toString() && props.document.value !== existing.runtime.lastEmittedValue) {
      existing.state = existing.state.update({ changes: { from: 0, to: existing.state.doc.length, insert: props.document.value },
        annotations: Transaction.addToHistory.of(false) }).state;
    }
    return existing;
  }

  const runtime: CodeMirrorRuntime = { props };
  const presentation = new Compartment();
  const editability = new Compartment();
  const language = new Compartment();
  const entry = {} as CodeMirrorSessionEntry;
  entry.runtime = runtime;
  entry.presentation = presentation;
  entry.editability = editability;
  entry.language = language;
  entry.revision = 0;
  entry.state = createEntryState(props, entry);
  setStudioCodeEditorSessionEntry(props.session, props.document.uri, entry);
  return entry;
}

function createEntryState(props: StudioCodeEditorEngineProps, entry: CodeMirrorSessionEntry): EditorState {
  entry.editingEnabled = !!props.documentEditing;
  // setState does not notify update listeners. An adopted owner state ends the previous local emission.
  clearLocalSyntaxTimer(entry.runtime);
  entry.runtime.showLocalSyntaxDiagnostics = true;
  entry.runtime.lastEmittedValue = undefined;
  entry.runtime.explicitCompletion = false;
  entry.runtime.recentJavaScriptInput = false;
  return EditorState.create({
      doc: props.document.value,
      selection: restoredSelection(props, entry),
      extensions: [
        history(),
        ...(props.documentEditing ? [ownerHistoryValue.init(() => snapshotOwnerValue(props.documentEditing!.historyValue)), ownerHistoryInversion] : []),
        entry.presentation.of(presentationExtensions(props.profile)),
        entry.editability.of(editabilityExtensions(props.readOnly, props.ariaLabel)),
        entry.language.of([]),
        indentOnInput(),
        bracketMatching(),
        syntaxHighlighting(studioHighlightStyle, { fallback: true }),
        Prec.highest(keymap.of(editorKeymap(entry.runtime))),
        createCodeMirrorCodeIntelligenceExtensions({
          document: props.document,
          completionProvider: request => entry.runtime.props.completionProvider
            ? entry.runtime.props.completionProvider(request)
            : entry.runtime.props.completions ?? null,
          hoverProvider: (document, position, signal) => entry.runtime.props.hoverProvider?.(document, position, signal) ?? null,
          signatureProvider: (document, position, signal) => entry.runtime.props.signatureProvider?.(document, position, signal) ?? null
        }),
        EditorView.domEventHandlers({
          focus: () => {
            entry.runtime.props.onFocus?.();
            return false;
          },
          blur: (_event, view) => {
            clearLocalSyntaxTimer(entry.runtime);
            entry.runtime.showLocalSyntaxDiagnostics = true;
            applyDiagnostics(view, entry.runtime.props.diagnostics, entry.runtime);
            cancelPendingCodeMirrorCompletion(view);
            clearCodeMirrorCompletionMessage(view);
            entry.runtime.explicitCompletion = false;
            entry.runtime.recentJavaScriptInput = false;
            entry.runtime.tabEscapeArmed = false;
            entry.runtime.props.onBlur?.();
            return false;
          },
          keydown: event => {
            if (event.key !== "Escape" && event.key !== "Tab") entry.runtime.tabEscapeArmed = false;
            return false;
          }
        }),
        EditorView.updateListener.of(update => handleUpdate(update, entry))
      ]
    });

}

function restoredSelection(props: StudioCodeEditorEngineProps, entry: CodeMirrorSessionEntry) {
  const pending = entry.pendingSelection;
  const selection = pending && pending.source === props.document.value && pending.key === ownerValueKey(props.documentEditing?.historyValue)
    ? pending.selection : entry.state?.selection.main ?? { anchor: 0, head: 0 };
  if (pending) entry.pendingSelection = undefined;
  return { anchor: Math.min(selection.anchor, props.document.value.length), head: Math.min(selection.head, props.document.value.length) };
}

const capturedEdits = new WeakMap<StudioCodeEditorSnapshot, { entry: CodeMirrorSessionEntry; revision: number; generation: number }>();
function createEditingController(view: EditorView, entry: CodeMirrorSessionEntry, generation: number) {
  const available = () => generation === authorizationGeneration && activeCodeMirrorViews.has(view) &&
    !entry.runtime.props.readOnly && !!entry.runtime.props.documentEditing;
  return {
    capture(): StudioCodeEditorSnapshot | null {
      if (!available()) return null;
      const range = view.state.selection.main;
      const snapshot = Object.freeze({ source: view.state.doc.toString(), selection: Object.freeze({ anchor: range.anchor, head: range.head }) });
      capturedEdits.set(snapshot, { entry, revision: entry.revision, generation });
      return snapshot;
    },
    apply(edit: Parameters<StudioCodeEditorController["apply"]>[0]) {
      const captured = capturedEdits.get(edit.expected);
      if (!available() || !captured || captured.entry !== entry || captured.revision !== entry.revision || captured.generation !== generation) return false;
      let payload: unknown;
      try { payload = snapshotOwnerValue(edit.historyValue); } catch { return false; }
      const { anchor, head } = edit.expected.selection;
      const { from, to } = edit.range ?? { from: Math.min(anchor, head), to: Math.max(anchor, head) };
      if (![from, to].every(Number.isInteger) || from < 0 || to < from || to > view.state.doc.length) return false;
      const length = view.state.doc.length - (to - from) + edit.insert.length;
      const selection = edit.selection ?? { anchor: from + edit.insert.length, head: from + edit.insert.length };
      if (![selection.anchor, selection.head].every(position => Number.isInteger(position) && position >= 0 && position <= length)) return false;
      view.dispatch({ changes: { from, to, insert: edit.insert }, selection, scrollIntoView: true,
        effects: setOwnerHistoryValue.of(payload), annotations: [isolateHistory.of("full"), Transaction.userEvent.of("input.insert.data")] });
      // dispatchRevealingInsertions reveals the whole insertion when the caret lands inside it.
      capturedEdits.delete(edit.expected);
      view.focus();
      return true;
    }
  };
}

function editingBookmark(state: EditorState, entry: CodeMirrorSessionEntry): StudioCodeEditorBookmark {
  const source = state.doc.toString(), key = ownerValueKey(state.field(ownerHistoryValue, false));
  const { anchor, head } = state.selection.main;
  const generation = authorizationGeneration;
  return { restore() {
    if (generation !== authorizationGeneration || entry.runtime.props.readOnly) return;
    entry.pendingSelection = { source, key, selection: { anchor, head } };
    for (const view of activeCodeMirrorViews) if (view.state === entry.state && view.state.doc.toString() === source &&
        ownerValueKey(view.state.field(ownerHistoryValue, false)) === key) {
      view.dispatch({ selection: { anchor, head }, annotations: Transaction.addToHistory.of(false) });
      entry.pendingSelection = undefined;
    }
  } };
}

function presentationExtensions(profile: StudioCodeEditorEngineProps["profile"]) {
  return profile === "expanded" ? [lineNumbers(), foldGutter(), highlightActiveLineGutter(), highlightActiveLine()]
    // The tab index says that the scrolling text can be reached with the keyboard.
    : [EditorView.lineWrapping, EditorView.contentAttributes.of({ tabindex: "0" })];
}

function editabilityExtensions(readOnly: boolean, ariaLabel: string) {
  return [
    EditorView.editable.of(!readOnly),
    EditorState.readOnly.of(readOnly),
    EditorView.contentAttributes.of({
      "aria-label": ariaLabel,
      "aria-readonly": String(readOnly)
    })
  ];
}

function startExplicitCompletion(view: EditorView, runtime: CodeMirrorRuntime): boolean {
  clearCodeMirrorCompletionMessage(view);
  // A running automatic query would otherwise finish under its original intent.
  if (!runtime.explicitCompletion && completionStatus(view.state) === "pending")
    cancelPendingCodeMirrorCompletion(view);
  const started = startCompletion(view);
  if (started) {
    runtime.explicitCompletion = true;
    runtime.recentJavaScriptInput = false;
  }
  return started;
}

function editorKeymap(runtime: CodeMirrorRuntime): KeyBinding[] {
  const completionBindings = completionKeymap.map(binding => binding.run === startCompletion
    ? { ...binding, run: (view: EditorView) => startExplicitCompletion(view, runtime) }
    : binding);
  const standard = [...completionBindings, ...defaultKeymap, ...historyKeymap, { key: "Ctrl-m", run: toggleTabFocusMode }];
  const hoverHelp = ["Ctrl-Shift-h", "F1", "Alt-i"].map(key => ({
    key,
    run: (view: EditorView) => {
      if (!runtime.props.hoverProvider) return false;
      void requestCodeMirrorKeyboardHover(view, {
        document: runtime.props.document,
        hoverProvider: runtime.props.hoverProvider
      });
      return true;
    }
  }));
  return [
    ...hoverHelp,
    {
      key: "Enter",
      run: view => acceptCompletion(view) || (runtime.props.profile === "compact"
        ? requestExpansion(runtime)
        : insertNewlineAndIndent(view))
    },
    {
      key: "Escape",
      run: view => {
        runtime.recentJavaScriptInput = false;
        if (dismissCodeMirrorIntelligence(view)) return true;
        runtime.tabEscapeArmed = true;
        return temporarilySetTabFocusMode(view);
      }
    },
    {
      key: "Tab",
      run: view => {
        if (runtime.tabEscapeArmed) {
          runtime.tabEscapeArmed = false;
          return false;
        }
        return indentMore(view);
      }
    },
    {
      key: "Shift-Tab",
      run: indentLess
    },
    ...standard.filter(binding => binding.key !== "Enter" && binding.key !== "Tab" && binding.key !== "Shift-Tab")
  ];
}

function handleUpdate(update: ViewUpdate, entry: CodeMirrorSessionEntry) {
  entry.state = update.state;
  const { runtime } = entry;
  // Typing that filters a keyboard-opened list keeps its intent, so a provider refresh reopens it (#5857). The intent
  // ends when the list closes: Escape, blur, applying an item, or a list with no matches.
  if (!completionStatus(update.state)) runtime.explicitCompletion = false;
  if (update.docChanged) {
    runtime.recentJavaScriptInput = runtime.props.document.language === "javascript" &&
      update.transactions.some(transaction => transaction.isUserEvent("input.type"));
    if (!update.transactions.every(transaction => transaction.annotation(Transaction.addToHistory) === false)) {
      scheduleLocalSyntaxDiagnostics(update.view, runtime);
    }
  } else if (!update.state.selection.eq(update.startState.selection)) {
    runtime.recentJavaScriptInput = false;
  }
  const ownerChanged = update.startState.field(ownerHistoryValue, false) !== update.state.field(ownerHistoryValue, false);
  if (!update.docChanged && !ownerChanged) return;
  entry.revision++;

  let insertedNewline = false;
  update.changes.iterChanges((_fromA, _toA, _fromB, _toB, inserted) => {
    insertedNewline ||= inserted.toString().includes("\n");
  });
  const document = { ...runtime.props.document, value: update.state.doc.toString() };
  runtime.lastEmittedValue = document.value;
  if (runtime.props.documentEditing) {
    const origin = update.transactions.some(transaction => transaction.isUserEvent("undo")) ? "undo"
      : update.transactions.some(transaction => transaction.isUserEvent("redo")) ? "redo"
        : update.transactions.some(transaction => transaction.isUserEvent("input.insert.data")) ? "insertion" : "input";
    runtime.props.onChange(document, { historyValue: update.state.field(ownerHistoryValue), origin,
      before: editingBookmark(update.startState, entry), after: editingBookmark(update.state, entry) });
  } else runtime.props.onChange(document);
  if (insertedNewline) {
    runtime.props.onNewline?.();
    if (runtime.props.profile === "compact") runtime.props.onExpand?.();
  }
}

function replayTypedMemberCompletion(view: EditorView, runtime: CodeMirrorRuntime) {
  if (!runtime.recentJavaScriptInput || runtime.props.readOnly) return;
  const { empty, head } = view.state.selection.main;
  if (!empty) return;
  const node = ensureSyntaxTree(view.state, head, 10)?.resolveInner(head, -1);
  const dot = node?.name === "PropertyName" ? node.prevSibling : node;
  // CodeMirror treats this transaction as implicit completion and the document stays unchanged.
  if (dot?.name === "." && dot.parent?.name === "MemberExpression") view.dispatch({ userEvent: "input.type" });
}

function requestExpansion(runtime: CodeMirrorRuntime) {
  runtime.props.onExpand?.();
  return true;
}

async function loadLanguageSupport(view: EditorView, language: string, entry: CodeMirrorSessionEntry) {
  const extensions = await loadCodeMirrorLanguageExtensions(language);
  try {
    view.dispatch({ effects: entry.language.reconfigure(extensions) });
    applyDiagnostics(view, entry.runtime.props.diagnostics, entry.runtime);
    replayTypedMemberCompletion(view, entry.runtime);
  } catch {
    // The component was unmounted while the optional language chunk was loading.
  }
}

function clearLocalSyntaxTimer(runtime: CodeMirrorRuntime) {
  if (runtime.localSyntaxTimer !== undefined) {
    clearTimeout(runtime.localSyntaxTimer);
    runtime.localSyntaxTimer = undefined;
  }
}

function scheduleLocalSyntaxDiagnostics(view: EditorView, runtime: CodeMirrorRuntime) {
  clearLocalSyntaxTimer(runtime);
  const hadLocalDiagnostics = runtime.showLocalSyntaxDiagnostics !== false;
  runtime.showLocalSyntaxDiagnostics = false;
  if (hadLocalDiagnostics) {
    // Dispatch outside EditorView.updateListener so clearing a fixed squiggle never nests transactions.
    queueMicrotask(() => {
      if (!activeCodeMirrorViews.has(view) || runtime.showLocalSyntaxDiagnostics !== false) return;
      applyCodeMirrorDiagnostics(view, runtime.props.diagnostics);
    });
  }
  runtime.localSyntaxTimer = setTimeout(() => {
    runtime.localSyntaxTimer = undefined;
    if (!activeCodeMirrorViews.has(view)) return;
    runtime.showLocalSyntaxDiagnostics = true;
    applyDiagnostics(view, runtime.props.diagnostics, runtime);
  }, localSyntaxDiagnosticIdleDelayMs);
}

function applyDiagnostics(view: EditorView, supplied: StudioCodeDiagnostic[], runtime: CodeMirrorRuntime) {
  const local = runtime.showLocalSyntaxDiagnostics === false ? [] : localSyntaxDiagnostics(view);
  applyCodeMirrorDiagnostics(view, [...supplied, ...local]);
}

function localSyntaxDiagnostics(view: EditorView): StudioCodeDiagnostic[] {
  const diagnostics: StudioCodeDiagnostic[] = [];
  const tree = ensureSyntaxTree(view.state, view.state.doc.length, 10) ?? syntaxTree(view.state);
  tree.iterate({
    enter(node) {
      if (!node.type.isError) return;
      const line = view.state.doc.lineAt(node.from);
      diagnostics.push({
        severity: "error",
        code: "STUDIO-SYNTAX",
        message: "Syntax error.",
        startLineNumber: line.number,
        startColumn: node.from - line.from + 1,
        endLineNumber: line.number,
        endColumn: Math.max(node.from - line.from + 2, node.to - line.from + 1)
      });
    }
  });
  return diagnostics;
}
