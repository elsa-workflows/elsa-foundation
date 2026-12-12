# Migrating from Elsa 3: the caller's identity

The Elsa 4 practice is on [Use the caller's identity in the process](../caller-identity.md). This page helps you find the Elsa 3 shapes that it replaces. It also helps you plan the change.

## Typical Elsa 3 shape

An Elsa 3 workflow could read the headers of the request that started it, also the Authorization header. So a workflow that had to know its caller did the work itself:

1. Read the bearer token from the request, with a custom activity or a script.
2. Take a claim from the token that identifies the calling party.
3. Find the settings of that party in configuration: how to report back, what it may do.
4. Keep the result in the state of the workflow, so that later steps can branch on it.

Every workflow that took requests repeated the same steps at its start. The rules about what a party may do were in the settings and in scripts.

In one analysed setup of 220 definitions:

- 8 activities read the security token of the request;
- the three transaction intakes identified the calling party from the bearer token as their first action. Each intake had its own copy of the same steps;
- in the whole setup, workflows read exactly one claim from the token: the identifier of the calling party. No workflow read a role or a scope. The policy of the endpoint checked these;
- a configuration function gave the name of that claim, so the name was at least in one place;
- only one of the three copies acted on a token that it could not read. The other two had no path for it;
- scripts found the settings of each party by a key from the token;
- 52 definitions kept a token or a connection description with credentials in workflow variables, so the host stored it with each run.

## How to recognise it

Search your export for:

- Activities that read a token, and scripts that read the request headers.
- Scripts that mention authorization, bearer, claims, subject, issuer or the name of a claim.
- A step near the start of a workflow that finds settings by a key from the request.
- Variables named after a party, a client or a partner, and conditions that compare them with a literal name.
- Fields in request bodies that state who the caller is, and whether a workflow trusts them.
- Variables whose name contains token, and where their value goes: into dispatches, into calls to other systems.

For each find, write down the claim that the workflow read and the business fact that the workflow wanted. Sort the claims in two groups:

- A claim about what the caller may do, such as a role or a scope, moves to the policy of the endpoint.
- A claim about who the caller is becomes a caller fact.

The second list is short, often one entry. The Elsa 4 intake must supply this list.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Workflow reads the Authorization header | Not possible. The host removes credential headers before a workflow sees the request |
| Token activity and claim script at the start of each workflow | One trusted intake that sets caller facts as declared workflow inputs |
| Claim names in scripts or in a configuration function | One mapping from claim to caller fact, which the platform team keeps. The workflow sees business names only |
| A role or scope read in a workflow | The policy on the endpoint |
| Per-party settings read in a script | A registry or decision table, read by the calling party |
| A rule on the caller inside a script or a settings object | A decision labelled as a question, with a business rejection as its "no" |
| The caller's token forwarded to another system | A connection for the process. The workflow gives the calling party as a business input where the other system needs it |
| Party or token carried in a state object | A typed input. The workflow gives it only to the sub-processes that decide on it |

The first row forces the change. A converted workflow that reads the token cannot get it. So you must change this shape before the workflow can run.

## What the converter does

- A custom token activity has no counterpart, unless you supply one. The converter reports a workflow that uses it.
- The converter changes a script that reads request headers. When the script runs, the Authorization header is not there to read.
- If the host does not register a configuration function, the converter refuses a script that calls it (`ELS3-JS-HOST-FUNCTION-MISSING`).
- The converter does not create the intake, the inputs or the decisions.

## Plan items

| Item | Owner |
|---|---|
| List every place where a workflow reads the token or the headers, with the fact that it wanted | Workflow engineer |
| Agree the caller facts for each workflow. Add them to the access matrix | Workflow engineer, with a domain expert |
| Build the intake that authenticates and sets the facts. Decide where it is | Platform team |
| Write the mapping from the claims of the identity provider to parties and roles | Platform team |
| Declare the facts as typed inputs. Remove the token steps | Workflow engineer |
| Move per-party settings into a registry or decision table | Workflow engineer and the platform team |
| Change each rule on the caller into a labelled decision with a rejection outcome | Workflow engineer, with a domain expert |
| Replace forwarded tokens with connections. Rotate each credential that runs stored | Platform team, with the operator |

A sound order is: first the intake and one workflow, from start to end, because every other workflow uses the same intake. Do this before you convert in bulk. Workflows that read the token do not run until this work is complete.
