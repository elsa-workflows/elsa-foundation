# Implementation Plan: Installed activities with child activities on the kernel host

**Branch**: `agent/claude/1265-kernel-installed-composites` | **Date**: 2026-12-11 | **Spec**: [spec.md](spec.md)

## Summary

A node whose registration is a public-contract composite maps to one internal engine node type,
`Kernel.Native.HostedComposite`, with its children placed per slot and its compiled structure kept on the node. The
engine forwards that node's composite callbacks to a host option, `NativeExecutionOptions.HostedComposites`
(`INativeHostedComposites`). The kernel host's implementation, `InstalledComposites`, creates the registered
`Elsa.Activities.CompositeActivity` in a fresh service scope for each callback, binds its inputs and hands it an
`Elsa.Activities.CompositeContext` over the engine's own context. No twin, no catalog entry, no per-activity mapper rule.

## Technical Context

**Language/Version**: C# / .NET 10
**Projects touched**: `Elsa.Workflows.Runtime.Native.Model` (adapter node, option, context members, recovery material,
iteration path), `Elsa.Workflows.Runtime.KernelHost` (mapper, registry availability, `InstalledComposites`),
`Elsa.Workflows.Runtime.KernelInProcessHosting` (wires the option).
**Testing**: xunit in `essentials/tests/Workflows/Runtime/KernelHost/Tests`; affected projects only, filtered. No
integration or whole-host suites (owner rule).

## Constitution Check

- Native.Model gains no package reference: the option and its records are Native types; only KernelHost, which already
  references `Elsa.Activities.Contracts`, sees the public contract.
- No public type is added: `INativeHostedComposites` and its records are public only because `NativeExecutionOptions`
  is; the adapter node and the context members are internal.
- Not alternative 3 of ADR 0101: the host does not implement a second callback contract per activity. The engine calls
  the contract class (through one adapter) inside the turn, with the contract's own context, state and rules.
- Not built on the twin model slice 10 deletes: nothing is added to `NativeActivityCatalog`, `NativeActivityShapes` or
  `LegacyActivitySource`'s bridges.

## Design

1. **Engine node.** `HostedComposite : CompositeActivity` (internal, Native.Model) carries the node's
   `HostedActivityRef` and forwards `Execute`, `OnChildCompleted`, `OnChildFaulted` to
   `CompositeContext.HostedComposites`; without the option it faults `hosted.unavailable`. `Hydrator` creates it for a
   hosted node of that type without evaluating inputs (the host binds them through the context). `Workflow` validation
   accepts it as a hosted node. `IterationPath` asks the option for a hosted parent's iteration.
2. **Node data.** `Node.Structure` (compiled payload, part of recovery material). Children carry their slot.
3. **Context members** (internal): structure, input by key, raw state, running activations with child node, tag and
   scope, child by id, tenant, liveness.
4. **Mapper.** `TypeOf`: a registration with no bridge whose descriptor kind is Composite maps to `HostedComposite`.
   `MapNode`: refuse background placement, credential and connection inputs, a slot the descriptor lacks and a
   structure of another kind or schema; set `Hosted` (type key, pinned version, not external, declared outcomes plus
   structure outcomes) and `Structure`; place children slot by slot. Inputs map by key as for hosted leaves.
5. **Registry.** `KernelActivityRegistry` keeps a composite available; leaves and waiting activities keep the refusal.
6. **Host.** `InstalledComposites` (KernelHost): per callback a scope, `IActivityRegistry.Find(type, pinned)`, create,
   bind `[ActivityInput]` properties by key, adapt the context, run, then fault on a thrown callback or a stalled
   composite. State is stored as `{ "version": n, "state": … }`.
7. **Old core.** The structure-input refusal of `InstalledActivities` names the contract way.

## Risks

- Determinism is on trust, as ADR 0101 says; the stalled check and the fresh object per callback catch the common breaks.
- Spec 1263 (PR #6870) edits the same mapper and installed-activity files; this branch merges main after it lands.
