import "./styles.css";

export { jsonLanguageAdapter, xmlLanguageAdapter, htmlLanguageAdapter, plainTextLanguageAdapter } from "./languages/documents";
export { StudioCodeEditor, studioCodeEditorCode } from "./StudioCodeEditor";
export { javaScriptLanguageAdapter } from "./languages/javascript";
export { liquidLanguageAdapter } from "./languages/liquid";
export {
  clearAllStudioCodeEditorSessions,
  clearStudioCodeEditorSessionScope,
  isStudioCodeEditorSessionRevoked,
  subscribeToStudioCodeEditorSessionRevocation,
  clearStudioCodeEditorSession,
  createStudioCodeEditorSession,
  getStudioCodeEditorSession
} from "./sessions/studioCodeEditorSessions";
export {
  createStudioCodeToolingProjection,
  projectStudioCodeDiagnostics
} from "./toolingProjection";
export type {
  StudioCodeToolingAuthoringContext,
  StudioCodeToolingCatalogClient,
  StudioCodeToolingCatalogPage,
  StudioCodeToolingCompletionItem,
  StudioCodeToolingDiagnostic,
  StudioCodeToolingDocument,
  StudioCodeToolingLanguageProjection,
  StudioCodeToolingProjectionOptions,
  StudioCodeToolingResult,
  StudioCodeToolingSignature,
  StudioCodeToolingSymbol
} from "./toolingProjection";
export type {
  StudioCodeCompletion,
  StudioCodeCompletionProvider,
  StudioCodeCompletionRequest,
  StudioCodeDiagnostic,
  StudioCodeDiagnosticSeverity,
  StudioCodeDocument,
  StudioCodeDocumentEditing,
  StudioCodeEditorBookmark,
  StudioCodeEditorController,
  StudioCodeEditorEdit,
  StudioCodeEditorSelection,
  StudioCodeEditorSnapshot,
  StudioCodeDocumentation,
  StudioCodeEditorAction,
  StudioCodeEditorProfile,
  StudioCodeEditorProps,
  StudioCodeEditorSession,
  StudioCodeHover,
  StudioCodeHoverProvider,
  StudioCodeLanguageAdapter,
  StudioCodeLanguageSupport,
  StudioCodeSignature,
  StudioCodeSignatureProvider
} from "./types";
