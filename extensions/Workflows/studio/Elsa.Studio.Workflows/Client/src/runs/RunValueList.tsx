import type { WorkflowRunValue } from "../workflow-model/workflowTypes";
import { RuntimeCapturedValue } from "./activities/RuntimeValueEvidence";

// Spec 1266: a run's variables or inputs, as its last commit holds them. A redacted value says why; one that holds
// nothing says so, apart from one that holds null.

export function RunValueList({ title, label = title, empty, values }: { title: string; label?: string; empty: string; values: WorkflowRunValue[] }) {
  return (
    <section className="wf-instance-section" aria-label={label}>
      <h3>{title}</h3>
      {values.length === 0 ? <p>{empty}</p> : (
        <div className="wf-runtime-input-list" role="list">
          {values.map(value => (
            <article className="wf-runtime-input" role="listitem" key={value.key}>
              <header><strong>{value.name}</strong></header>
              {value.isRedacted ? <p>Hidden: {value.redactionReason || "this value is redacted."}</p>
                : value.presence === "absent" ? <p>No value</p>
                : <RuntimeCapturedValue value={value.presence === "null" ? null : value.value} />}
            </article>
          ))}
        </div>
      )}
    </section>
  );
}
