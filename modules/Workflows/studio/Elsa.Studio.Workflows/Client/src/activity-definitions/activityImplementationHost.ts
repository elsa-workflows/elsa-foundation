import { createContext, type RefObject } from "react";
import type { StudioActivityDefinitionImplementationState } from "@elsa-workflows/studio-sdk";
import type { GraphAuthoringView } from "../canvas/GraphAuthoringView";

/** Where the user is in an implementation editor, so that undo and redo can go back there. */
export interface ActivityImplementationView {
  capture(): GraphAuthoringView;
  restore(view: GraphAuthoringView, value: StudioActivityDefinitionImplementationState): void;
}

/** What an implementation editor shares with the page around it. */
export interface ActivityImplementationHost {
  /** The editor is the view on screen. It stays mounted behind the other views, and must not answer keys there. */
  active: boolean;
  /** An editor with a canvas fills this in. The page has the undo and redo. */
  viewRef: RefObject<ActivityImplementationView | null>;
}

export const ActivityImplementationHostContext = createContext<ActivityImplementationHost>({ active: true, viewRef: { current: null } });
