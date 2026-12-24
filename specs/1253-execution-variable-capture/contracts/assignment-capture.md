# Assignment capture contract

The existing workflow declaration HTTP model accepts `captureAssignments: true` on at most one root variable.
Retained run inspection lists bounded assignment occurrence pages ordered by revision and ordinal. Metadata
includes an explicit captured, omitted, expired, or erased status. The separately authorized payload read
returns the original JSON for only an available occurrence. Whole-occurrence payload erasure uses the
existing workflow run management boundary and retains the occurrence.

`GET /runtime/workflows/instances/{workflowExecutionId}/history/variable-assignments` lists up to
100 occurrences. Each item contains its revision, ordinal, declaration, activity execution, timestamp
and status. Continue with both `afterRevision` and `afterOrdinal` from the last item in the page.

`GET` and `DELETE` on that route followed by `/{revision}/{ordinal}/payload` address the exact
occurrence. `GET` responds with `status` and `value`. A `Captured` response can contain JSON null;
`Omitted`, `Expired` and `Erased` have no available payload. `DELETE` uses the ordinary run
management permission and is idempotent for a retained occurrence.
