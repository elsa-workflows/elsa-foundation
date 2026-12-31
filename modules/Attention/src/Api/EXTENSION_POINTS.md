# Attention API extension points

The API serves what [Core](../Core/EXTENSION_POINTS.md) collects. This package adds two contributors.

| Contributor | Composition |
| --- | --- |
| `ShellActivationAttentionContributor` | `AttentionApi` registers it when the host provides `IShellActivationDiagnostics`. It reports recorded activation failures until recovery. |
| `ModularityAttentionContributor` | Enable `ModularityAttention` with the Attention and Modularity APIs to report catalog and schema issues. |
