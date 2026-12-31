# Decisions extension points

The [Core package](../Core/README.md) supplies the following scoped services. `AddDecisions()` and the `Decisions` shell feature share their defaults. Each contract accepts one explicit selection.

| Core contract | Default | Selection | Responsibility |
| --- | --- | --- | --- |
| `IDecisionCompiler` | `DecisionEngine` | `UseDecisionCompiler<TCompiler>()` | Compile the supported profile safely and identify immutable semantics. |
| `IDecisionEvaluator` | `DecisionEngine` | `UseDecisionEvaluator<TEvaluator>()` | Validate the artifact and compute bounded results and truthful traces. |

A host may select either service before or after adding Decisions. The other default remains available. A choice of `DecisionEngine` is explicit too. A second selection fails without removing the first. Keyed services are independent.

An existing unkeyed registration is preserved at setup. Use the selection methods for new code. Raw `AddScoped` appends a registration and bypasses selection checks after setup. Standard DI then resolves the last registration. The shell checks for missing or duplicate registrations at startup.

Profile and semantics IDs are compatibility contracts. Retain the original interpreter for existing artifacts or introduce a new identity for changed behavior. Publication must refuse unavailable semantics.
