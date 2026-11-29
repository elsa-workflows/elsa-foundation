# Elsa 3 Import for Studio

`Elsa.Studio.Elsa3Import` is an optional Elsa 4 Studio module for migrating Elsa 3 workflow exports. Enable the
`Elsa3ImportStudio` shell feature on the Studio host. It depends on `WorkflowsStudio`; the importer is not part of
the Workflows module. The selected backend must advertise the `elsa.api.elsa3-import` v1 capability with
`import-collections` and `apply-drafts` links. Backend migration features are configured separately.

### Cross-domain contributions

The module contributes the **Import from Elsa 3** Library entry, owns the `/workflows/activity-definitions/import-elsa3`
route, and adds the corresponding action to the Workflows-owned Activity Definitions → Tools Slot.