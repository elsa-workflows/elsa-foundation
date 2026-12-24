# Elsa 3 Import for Studio

`Elsa.Studio.Elsa3Import` is a separately packaged Elsa 4 Studio module for migrating Elsa 3 workflow exports. Studio
Workbench enables the `Elsa3ImportStudio` shell feature by default; other Studio hosts can opt in by loading this
module and enabling its shell feature. It depends on `WorkflowsStudio`; the importer is not part of the Workflows
module. The selected backend must advertise the `elsa.api.elsa3-import` v1 capability with `import-collections` and
`apply-drafts` links. Without those links, the UI entry, Tools action, and import route are unavailable. Backend
migration features are configured separately.

### Cross-domain contributions

The module contributes the **Import from Elsa 3** Library entry, owns the `/workflows/activity-definitions/import-elsa3`
route, and adds the corresponding action to the Workflows-owned Activity Definitions → Tools Slot.