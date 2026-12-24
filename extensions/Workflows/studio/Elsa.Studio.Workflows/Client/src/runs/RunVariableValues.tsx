import type { WorkflowVariableValue } from "../workflow-model/workflowTypes";
import { RuntimeCapturedValue } from "./activities/RuntimeValueEvidence";

// Spec 1266: each workflow variable's current value, as the run's last commit holds it. A redacted variable says why;
// a variable that holds nothing says so, apart from one that holds null.

export function RunVariableValues({ variables }: { variables: WorkflowVariableValue[] }) {
  return (
    <section className="wf-instance-section" aria-label="Current variable values">
      <h3>Current values</h3>
      {variables.length === 0 ? <p>This workflow declares no variables.</p> : (
        <div className="wf-runtime-input-list" role="list">
          {variables.map(variable => (
            <article className="wf-runtime-input wf-workflow-variable" role="listitem" key={variable.key}>
              <header><strong>{variable.name}</strong></header>
              {variable.isRedacted ? <p>Hidden: {variable.redactionReason || "this value is redacted."}</p>
                : variable.presence === "absent" ? <p>No value</p>
                : <RuntimeCapturedValue value={variable.presence === "null" ? null : variable.value} />}
            </article>
          ))}
        </div>
      )}
    </section>
  );
}
