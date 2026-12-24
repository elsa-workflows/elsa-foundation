# In-process Actor hosting

Select `WorkflowsRuntimeKernelInProcessHosting` in the default shell for runtime-only hosts. The feature starts the same Actor Foundation owner, restores the same published slots, and serves the same published artifact and source-reference contract as the web host. In-process callers use the shell's `IWorkflowStartDispatcher`.

The built-in SQLite composition uses the existing Runtime EF artifact and publication stores. Configure the Actor store and the workflow control stores through their existing settings, including the Runtime store's recovery continuation setting. The feature composes the Actor Prepare, publication startup, owner startup and stop lifecycle phases.

The [web hosting package](https://github.com/elsa-workflows/elsa-foundation/blob/889333b648f4a136c38eab3adff0086491de1df1/essentials/src/Workflows/Runtime/KernelHosting/README.md) composes the same runtime with the retained REST API and opt-in workflow HTTP ingress. Its existing feature identifiers and package remain the entry point for Workbench and Foundation web profiles.

## Embed Elsa in an app

An app that only wants to run workflows does not compose this feature itself. It calls `AddElsa` from the [`Elsa.Hosting` package](https://github.com/elsa-workflows/elsa-foundation/tree/main/extensions/Hosting/src/Elsa.Hosting).
