# Extension points — Expressions.JavaScript domain

The JavaScript binding surface is intentionally closed. `JavaScriptFeature` contributes a
`PortableJavaScriptExpressionHandler` to the portable evaluator and an authoring descriptor. A
binding receives only its serialized source, options, capability profile, and immutable declared
parameters.

There are no binding-time script pre/post-processors, events, library injectors, configuration host
functions, workflow contexts, raw Jint engine factories, mutable JavaScript execution contexts,
delegate-backed host functions, or service-location seams. Extending the binding language requires
a separately reviewed capability profile; a global registration cannot join `binding-pure-v1`.

Jint reuses immutable prepared syntax under weak source-string ownership, with separate preparation for value
bindings and script activities. A bounded, hash-only weak index also reuses script preparation across freshly
hydrated equal source strings; dead source/preparation is not kept alive by that index. Arguments, variables,
limits, cancellation and engine state remain per evaluation;
discarding executable source also releases its preparation. No engine or evaluated result is cached.

`IJavaScriptScriptEvaluator` is a separate typed activity-script contract used by `RunJavaScript`.
It accepts one explicit JSON argument document and returns JSON. It is not registered as an
expression handler, cannot evaluate canonical input bindings, and shares only the closed
`IsolatedJintEngine` implementation with portable expression evaluation.

Both evaluator contracts report a failed parse, a thrown error or an exceeded time, statement, recursion or memory
limit as `JavaScriptEvaluationException` from `Elsa.Expressions.JavaScript.Core`, with the engine's error as the inner
exception and, when the failure has one, its line and column in the source as the author wrote it. Cancellation
surfaces as `OperationCanceledException`. A replacement engine keeps this contract, so no engine type reaches a caller.

## Cross-references

- JS type declarations for the design surface: [`Elsa.Expressions.JavaScript.Rendering/EXTENSION_POINTS.md`](../Rendering/Elsa.Expressions.JavaScript.Rendering/EXTENSION_POINTS.md).
- Base expression descriptor registration: [`Elsa.Expressions/EXTENSION_POINTS.md`](../../Elsa.Expressions/EXTENSION_POINTS.md).
- Repo-wide index: [`../../EXTENSION_POINTS.md`](../../../../../EXTENSION_POINTS.md).
- Value-flow contract: [`../../../../specs/095-value-flow-redesign/contracts/expression-and-import-contract.md`](../../../../../specs/095-value-flow-redesign/contracts/expression-and-import-contract.md).
