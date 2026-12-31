/** The Get started steps, kept apart from the widget body so registration stays light. */
export interface GetStartedSnapshot {
  /** Absent when the user may not see workflows. */
  definitionExists?: boolean;
  /** Absent when the user may not see runs. */
  runExists?: boolean;
}

export type GetStartedStepId = "create" | "run" | "inspect";

export interface GetStartedStep {
  id: GetStartedStepId;
  title: string;
  hint: string;
  done: boolean;
}

/** The steps this user can finish: none without access to workflows, only the first without access to runs. */
export function getStartedSteps({ definitionExists, runExists }: GetStartedSnapshot): GetStartedStep[] {
  if (definitionExists === undefined) return [];
  const create: GetStartedStep = { id: "create", title: "Create a workflow", hint: "Give it a name and add activities in the editor.", done: definitionExists };
  if (runExists === undefined) return [create];
  return [
    create,
    { id: "run", title: "Run it", hint: "Start it by hand from the editor.", done: runExists },
    { id: "inspect", title: "See what happened", hint: "Open the run and follow each step.", done: runExists }
  ];
}
