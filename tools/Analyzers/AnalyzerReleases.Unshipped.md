; Unshipped analyzer release

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
ELSANAME001 | Naming | Error | Type name uses a retired term
ELSANAME002 | Naming | Error | Namespace uses a retired term
ELSANAME003 | Naming | Error | Retired-term configuration is invalid
ELSAARCH001 | Architecture | Info | Reference to a private capability implementation
ELSAARCH002 | Architecture | Info | Reference to another capability's HTTP endpoint
ELSAARCH003 | Architecture | Info | Standalone type name describes only a role
ELSAARCH004 | Architecture | Info | Cannot establish the owner of a capability dependency
ELSAAUTH001 | Authorization | Error | Protected operation needs exactly one explicit policy
ELSAAUTH002 | Authorization | Error | Unsupported protected service shape
ELSAAUTH003 | Authorization | Error | Protected operation needs an exact implementation and policy signature
