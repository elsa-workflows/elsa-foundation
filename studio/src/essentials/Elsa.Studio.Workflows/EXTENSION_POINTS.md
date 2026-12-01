# Workflows Studio extension points

### Activity Definitions collection actions

**Slot:** `workflow.activity-definitions.collection-actions` (owned by `Elsa.Studio.Workflows`).

Register a `StudioActivityDefinitionCollectionActionContribution` with `api.activityDefinitionCollectionActions?.add(...)`.
Supply a stable `id`, a `routeId` registered through the Studio route Slot, and optionally `order` and `requiresBackend`.
Workflows renders the available actions under **Activity Definitions → Tools**, ordered by the registry, using each
destination's label and the host router. Missing, unavailable and parameterized destinations are omitted. Put the
destination's backend requirements on its route so the same check also applies to direct bookmarks.

**Cross-domain contribution:** `Elsa.Studio.Elsa3Import` adds **Import from Elsa 3** when its optional shell feature is active.