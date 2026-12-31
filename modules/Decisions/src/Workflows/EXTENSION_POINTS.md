# Decision workflow publication

## IDecisionPublicationAuthorizer

When a workflow references a decision, publication must check the publisher's read and source
permissions for the asset in its tenant before loading it. Implement `IDecisionPublicationAuthorizer`
when the host supplies a trusted publisher outside HTTP. Resolve the caller from the current scope.
Pass on cancellation and throw on denial or missing authority. Execution still checks the current
invocation identity. A published decision pin confers no permissions.

Add the integration alongside the host's decision compiler, persistence and workflow services.

```csharp
services.AddDecisionsWorkflows()
    .UseDecisionPublicationAuthorizer<HostPublicationAuthorizer>();
```

The authorizer is scoped. Select it once, before or after adding the integration.
A second explicit selection throws during registration. Without an authorizer the plain
registration refuses publication of decision references and installs no HTTP context accessor.

The `DecisionsWorkflows` shell feature adds the same integration and supplies the HTTP default.
It checks the authenticated principal for `DecisionPermissions.Read` and then
`DecisionPermissions.Source` on the same tenant and asset. A host selection takes precedence.
Enabling the feature and using plain registration together installs the activity only once.
