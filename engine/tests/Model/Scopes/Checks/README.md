# Variable scope checks

A reusable activity's body and a container can declare variables of their own. The engine keeps them in scopes in the run's stored state: a scope belongs to one running step and ends with it.

`ScopeChecks` runs such workflows on two simulated hosts and checks that:

- a body keeps its variables over waits and when another host takes the run over, also before the body has started;
- a write goes to the nearest variable of that name, and a reusable activity's body sees nothing outside the activity;
- a scope ends with its owner, however that ends: completed, faulted, cancelled, terminated or passed over as an incident.

`StoredScopeChecks` reads stored states whose scopes make no sense, which the engine must refuse.

```
dotnet run --project engine/tests/Model/Scopes/Checks -c Release
```
