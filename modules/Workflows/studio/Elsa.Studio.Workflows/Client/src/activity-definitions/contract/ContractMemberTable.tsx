import type { ReactNode } from "react";
import { Plus, Trash2 } from "lucide-react";
import { StudioButton } from "@elsa-workflows/studio-ui";

/** The inputs, outputs or outcomes of a reusable activity, edited in the rows of a table. */
export function ContractMemberTable({ title, description, addLabel, addDisabled, emptyLabel, headers, isEmpty, onAdd, children }: {
  title: string;
  description: string;
  addLabel: string;
  addDisabled: boolean;
  emptyLabel: string;
  headers: string[];
  isEmpty: boolean;
  onAdd(): void;
  children: ReactNode;
}) {
  return (
    <section className="wf-properties-section wf-arguments-section">
      <div className="wf-properties-section-head">
        <div><h3>{title}</h3><p className="wf-muted">{description}</p></div>
        <StudioButton variant="default" size="md" className="wf-properties-add" onClick={onAdd} disabled={addDisabled}><Plus size={14} aria-hidden="true" />{addLabel}</StudioButton>
      </div>
      {isEmpty ? (
        <p className="wf-muted">{emptyLabel}</p>
      ) : (
        <table className="wf-properties-table">
          <thead>
            <tr>
              {headers.map(header => <th key={header}>{header}</th>)}
              <th scope="col"><span className="wf-sr-only">Actions</span></th>
            </tr>
          </thead>
          <tbody>
            {children}
          </tbody>
        </table>
      )}
    </section>
  );
}

/** The last cell of a row. Without a `removeLabel` the row can't be removed. */
export function ContractMemberActionsCell({ removeLabel, disabled, onRemove, children }: { removeLabel?: string; disabled: boolean; onRemove(): void; children: ReactNode }) {
  return (
    <td>
      {children}
      {removeLabel ? <button type="button" className="wf-properties-remove" aria-label={removeLabel} title={removeLabel} onClick={onRemove} disabled={disabled}>
        <Trash2 size={14} />
      </button> : null}
    </td>
  );
}
