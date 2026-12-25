import React from "react";
import { StudioTableContainer } from "@elsa-workflows/studio-ui";

/** A short read-only table inside a page section. */
export function FactTable({ label, headers, rows }: { label: string; headers: string[]; rows: React.ReactNode[][] }) {
  return <StudioTableContainer role="region" aria-label={`${label} table`} tabIndex={0}>
    <table className="studio-table fact-table">
      <thead><tr>{headers.map(header => <th key={header} scope="col">{header}</th>)}</tr></thead>
      <tbody>{rows.map((cells, index) => <tr key={index}>{cells.map((cell, column) => <td key={column}>{cell || "—"}</td>)}</tr>)}</tbody>
    </table>
  </StudioTableContainer>;
}
