import { useState } from "react";
import { useStudioWorkspaceRetainedEffect, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { StudioEditorPage, StudioShellBreadcrumbs } from "@elsa-workflows/studio-ui";
import { FormDesigner } from "./FormDesigner";
import { actor, formDefinition, message, type FormDefinition } from "./taskApi";
import { formsPath } from "./taskNavigation";

export function FormEditorPage({ api, id, navigate }: { api: ElsaStudioModuleApi; id: string; navigate(path: string): void }) {
  const [opened, setOpened] = useState<{ definition: FormDefinition; canEdit: boolean }>();
  const [error, setError] = useState<string | null>(null);
  const [autosave, setAutosave] = useState(true);
  const [attempt, setAttempt] = useState(0);
  const reload = () => { setOpened(undefined); setError(null); setAttempt(value => value + 1); };
  // A form that returns to the foreground keeps its edits, so it only loads again after a failure.
  useStudioWorkspaceRetainedEffect(() => {
    let current = true;
    void Promise.all([formDefinition(api, id), actor(api)]).then(
      ([definition, user]) => { if (current) setOpened({ definition, canEdit: user.canManageForms }); },
      cause => { if (current) setError(message(cause)); }
    );
    return () => { current = false; };
  }, [api, id, attempt], () => { if (error) reload(); });

  if (opened) return <FormDesigner key={opened.definition.revision} api={api} opened={opened.definition} canEdit={opened.canEdit} autosave={autosave} onAutosaveChange={setAutosave} navigate={navigate}
    onReload={reload} onReopen={definition => setOpened({ ...opened, definition })} />;
  return <StudioEditorPage title={id} subject="form" loading={!error} error={error} onRetry={reload}
    breadcrumbs={<StudioShellBreadcrumbs items={[{ label: "Task forms", onClick: () => navigate(formsPath()) }]} current={id} />} />;
}
