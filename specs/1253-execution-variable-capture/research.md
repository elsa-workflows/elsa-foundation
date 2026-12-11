# Production design research

- Carry an optional default-omitted flag through `VariableDefinition`, executable compilation and behavioral
  hashing. The Native mapper uses the exact durable executable and the declaration key, with no draft dependency.
- Use the existing qualified root checkpoint transaction, including held first-turn promotion. The metadata
  and payload are separate rows. The research journal cannot support independent payload erasure and stays separate.
- Reuse kernel ordinary-run scope and inspection/payload permissions for reads, and the existing run-management
  permission for erasure. Audit the successful reveal in the relational payload transaction.
- Project current payload availability without payload bytes on ordinary history reads. Use a host ceiling and
  explicit shape allowlist at assignment time. The existing terminal-output projection needs no capture coupling.
