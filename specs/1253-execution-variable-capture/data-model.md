# Data model

A published root variable has a stable key and optional capture flag. The host approves a declared shape
and configures history byte and lifetime bounds. Each occurrence belongs to the exact tenant and run and
is identified within that run by checkpoint revision and assignment ordinal. The occurrence also stores
the declaration key and responsible activity execution. Omitted entries contain the budget disposition.

A payload record owns the JSON bytes separately and keeps its expiry time. It can be deleted without
changing the occurrence identity or its position. A metadata-only audit record identifies the caller and
occurrence. A captured null occupies a payload record with the JSON value `null`.
