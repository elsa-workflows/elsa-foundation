import React from "react";
import { OverflowMenu } from "../disclosure/OverflowMenu";
import { studioRowInteraction } from "../data-grid/rowInteraction";
import { StudioTableContainer } from "../layout/Page";
import type { StudioCollectionPageColumn, StudioCollectionPageProps, StudioCollectionPageSelection } from "./CollectionPage";
import "./CollectionPage.css";

const placeholderRows = 5;
export const canSelect = <T,>(selection: StudioCollectionPageSelection<T>, item: T) => selection.canSelect?.(item) ?? true;

function ItemName<T>({ column, item }: { column: StudioCollectionPageColumn<T>; item: T }) {
  const detail = column.detail?.(item);
  return <>{column.render(item)}{detail ? <div className="studio-collection-detail">{detail}</div> : null}</>;
}

/** Without items, the table shows placeholder rows. Roles are explicit because the phone layout replaces the table display. */
export function CollectionTable<T>({ title, items, getKey, columns, onOpen, getRowLabel, getRowTitle, rowActions, selection, loadingLabel }:
  Pick<StudioCollectionPageProps<T>, "title" | "items" | "getKey" | "columns" | "onOpen" | "getRowLabel" | "getRowTitle" | "rowActions" | "selection"> & { loadingLabel?: string }) {
  const cells = (render: (column: StudioCollectionPageColumn<T>, index: number) => React.ReactNode) => columns.map((column, index) => {
    const content = render(column, index);
    return <td key={column.id} role="cell" data-kind={column.kind} data-priority={column.priority} data-muted={content === "—" ? "true" : undefined}>{content}</td>;
  });
  const actions = items.map(item => rowActions?.getItems(item) ?? []);
  // Until the items are known, the column stands for the actions they can have.
  const hasActions = rowActions && (items.length === 0 || actions.some(({ length }) => length > 0));
  const selectable = selection ? items.filter(item => canSelect(selection, item)).map(getKey) : [];
  const selectedCount = selectable.filter(key => selection?.selected.has(key)).length;
  const select = (keys: readonly string[], selected: boolean) => {
    const next = new Set(selection?.selected);
    for (const key of keys) if (selected) next.add(key); else next.delete(key);
    selection?.onChange(next);
  };
  // Rows that open take the focus and scroll into view. Other tables need a stop of their own to scroll by keyboard.
  const scrollStop = onOpen ? {} : { role: "region", "aria-label": `${title} table`, tabIndex: 0 };
  return <StudioTableContainer className="studio-collection-results" {...scrollStop}>
    {items.length === 0 ? <span className="studio-collection-loading" role="status">{loadingLabel}</span> : null}
    <table className="studio-table" role="table" aria-label={title}>
      <thead role="rowgroup"><tr role="row">{columns.map((column, index) =>
        <th key={column.id} role="columnheader" scope="col" data-kind={column.kind} data-priority={column.priority}>
          {index === 0 && selectable.length > 0 ? <input type="checkbox" className="studio-collection-select" aria-label="Select all loaded items"
            ref={input => { if (input) input.indeterminate = selectedCount > 0 && selectedCount < selectable.length; }}
            checked={selectedCount === selectable.length} onChange={event => select(selectable, event.currentTarget.checked)} /> : null}
          {column.header}</th>)}
        {hasActions ? <th role="columnheader" scope="col" data-kind="actions">Actions</th> : null}</tr></thead>
      <tbody role="rowgroup">
        {items.length === 0
          ? Array.from({ length: placeholderRows }, (_, index) => <tr key={index} aria-hidden="true">{cells(() => <span className="studio-skeleton" />)}</tr>)
          : items.map((item, index) => <tr key={getKey(item)} role="row" aria-selected={selection?.selected.has(getKey(item))}
              aria-label={getRowLabel?.(item)} title={getRowTitle?.(item)}
              {...studioRowInteraction<HTMLTableRowElement>(onOpen && (() => onOpen(item)))}>
              {cells((column, index) => index > 0 ? column.render(item) : selection && selectable.includes(getKey(item))
                ? <div className="studio-collection-selectable"><input type="checkbox" className="studio-collection-select" aria-label={`Select ${selection.getLabel(item)}`}
                    checked={selection.selected.has(getKey(item))} onChange={event => select([getKey(item)], event.currentTarget.checked)} /><div><ItemName column={column} item={item} /></div></div>
                : <ItemName column={column} item={item} />)}
              {hasActions ? <td role="cell" data-kind="actions">{actions[index].length > 0 ? <OverflowMenu ariaLabel={`Actions for ${rowActions.getLabel(item)}`} items={actions[index]} /> : null}</td> : null}
            </tr>)}
      </tbody>
    </table>
  </StudioTableContainer>;
}
