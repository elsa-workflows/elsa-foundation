# BPMN Core extension points

This package registers nothing.

## Authored-document failure boundary

`BpmnDocumentSourceException` is the public refusal for malformed authored document source. Design's JSON/XML parsers
preserve the original parser exception in `InnerException` and identify the physical node/process or projected
node/scope. It derives from `InvalidOperationException` so generic Design/Publishing refusal handling remains
compatible.
