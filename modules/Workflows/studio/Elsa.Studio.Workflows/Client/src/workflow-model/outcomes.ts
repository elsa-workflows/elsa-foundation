/**
 * The outcome a name stands for, as the server reads it (FlowchartEndpoint.NormalizePort): a missing, null or blank
 * name is Done. Use it for every Flowchart connection port and case label read from a document.
 */
export const normalizeOutcome = (name: unknown) => typeof name === "string" && name.trim() || "Done";
