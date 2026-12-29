# Design choices

The current heavy-package guard examines package references. A FrameworkReference can remain invisible, as HTTP Core and the former Identity dependency demonstrate. A successful repository build can inherit a web framework and therefore cannot prove minimal installation. Use both dependency paths and an isolated execution.

The earlier exact-grant matrix excluded one failure status. [The strengthened test](https://github.com/elsa-workflows/elsa-foundation/pull/7697) now checks the successful outcome. Compare the success body and mutation count with the separate lifecycle proof. A normal call, Can preview and optional Try call are distinct observations. Do not reuse a preview as a grant.
