# Elsa.Decisions.Core

Compile a decision table and evaluate it with a caller’s inputs. This package works on plain .NET. It has no dependency on CShells, HTTP, EF Core, workflow hosting or Studio.

```csharp
using Elsa.Decisions.Core;
using Microsoft.Extensions.DependencyInjection;

services.AddDecisions();
```

Resolve `IDecisionCompiler` and `IDecisionEvaluator` in a scope. Both use `DecisionEngine` by default. A caller that needs no composition can instantiate the engine directly.

```csharp
var engine = new DecisionEngine();
var compilation = engine.Compile(dmnXml);
if (!compilation.Success)
    return;

var result = engine.Evaluate(compilation.Artifact!, new Dictionary<string, DecisionValue>
{
    ["amount"] = new("number", "9007199254740993")
});
```

Use `UseDecisionCompiler<TCompiler>()` or `UseDecisionEvaluator<TEvaluator>()` on the service collection to select one scoped implementation per contract. Select before or after `AddDecisions()`. A second explicit selection fails. See the [extension contracts](../Elsa.Decisions/EXTENSION_POINTS.md).

## Execution contract

Compilation checks the [supported DMN profile](../../../../docs/reference/decisions-dmn-profile.md) before returning a frozen artifact. The source XML and the canonical executable have separate identities. Preserve the original XML in the owning application. The evaluator checks the executable bytes, semantics, digest and bounds on every call. A constructor, deserialization or a source hash alone cannot establish publication provenance.

Provide exact tagged scalars. Use invariant decimal text for numbers, including values above 2^53, lowercase text for booleans and a null value for null. Compound results contain the same tagged scalars. Use `DecisionValue.TryNormalize` to check a scalar against the evaluator’s rules and get its canonical value. Saving a test case preserves the original number text. Traces come from the actual matcher, including later FIRST matches. A budget failure or cancellation never yields partial success.

Compilation and evaluation do not persist data, publish decisions or perform business actions. The host owns access control and retention of inputs, source, results and evidence. See the [glossary](../../../../docs/glossary/root.md).
