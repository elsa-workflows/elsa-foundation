# Elsa.Decisions

Enable the `Decisions` feature to use the [Core compiler and evaluator](../Core/README.md) in a shell. The feature delegates to the same `AddDecisions()` registration and checks at startup that each contract has one unkeyed implementation.

Applications that only need compilation and evaluation can install `Elsa.Decisions.Core` on its own. Asset design, publication, storage, workflow integration and HTTP remain separate choices. See the [extension contracts](EXTENSION_POINTS.md).
