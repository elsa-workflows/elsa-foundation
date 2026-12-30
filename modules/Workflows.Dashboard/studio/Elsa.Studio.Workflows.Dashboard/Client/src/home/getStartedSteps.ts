/** The Get started steps, kept apart from the widget body so registration stays light. */
export interface GetStartedSnapshot {
  definitionExists: boolean;
  runExists: boolean;
}

export type GetStartedStepId = "create" | "run" | "inspect";

export interface GetStartedStep {
  id: GetStartedStepId;
  title: string;
  hint: string;
  done: boolean;
}

export function getStartedSteps(snapshot: GetStartedSnapshot | undefined): GetStartedStep[] {
  const definitionExists = Boolean(snapshot?.definitionExists);
  const runExists = Boolean(snapshot?.runExists);
  return [
    { id: "create", title: "Create a workflow", hint: "Give it a name and add activities in the editor.", done: definitionExists },
    { id: "run", title: "Run it", hint: "Start it by hand from the editor.", done: runExists },
    { id: "inspect", title: "See what happened", hint: "Open the run and follow each step.", done: runExists }
  ];
}
