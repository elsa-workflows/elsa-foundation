---
id: migrate-caller-identity
title: "Migrating from Elsa 3: the caller's identity"
practice: caller-identity
---

# Migrating from Elsa 3: the caller's identity

The Elsa 4 practice is on [Use the caller's identity in the process](../caller-identity.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

An Elsa 3 workflow could read the headers of the request that started it, the Authorization header included. A workflow that needed to know its caller therefore did the work itself:

1. Read the bearer token from the request, with a custom activity or a script.
2. Take a claim from it that identifies the calling party.
3. Look up that party's settings in configuration: how to report back, what it may do.
4. Carry the result along in the process state, for later steps to branch on.

The same steps were repeated at the start of every process that took requests. Rules about what a party may do sat in the settings and in scripts.

In one analysed setup of 220 definitions:

- 8 activities read the security token of the request;
- the three transaction intakes identified the calling party from the bearer token before doing anything else, each in its own copy of the same steps;
- across the whole setup, workflows read exactly one claim from the token: the identifier of the calling party. No workflow read a role or a scope; those were left to the endpoint's policy;
- the name of that claim came from a configuration function, so it was at least in one place;
- only one of the three copies handled a token that could not be read; the other two had no path for it;
- per-party settings were looked up in scripts by a key taken from the token;
- 52 definitions held a token or a connection description with credentials in workflow variables, so it was stored with each run.

## How to recognise it

Search your export for:

- Activities that read a token, and scripts that read the request headers.
- Scripts that mention authorization, bearer, claims, subject, issuer or the name of a claim.
- A step near the start of a workflow that looks up settings by a key from the request.
- Variables named after a party, a client or a partner, and conditions that compare them with a literal name.
- Fields in request bodies that state who the caller is, and whether a workflow trusts them.
- Variables whose name contains token, and where their value travels: into dispatches, into calls to other systems.

For each find, write down the claim that was read and the business fact that the workflow wanted. Sort the claims in two groups. A claim about what the caller may do (a role, a scope) moves to the endpoint's policy. A claim about who the caller is becomes a caller fact. The second list is short, often one entry, and it is what the Elsa 4 intake has to supply.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Workflow reads the Authorization header | Not possible: credential headers are removed before a workflow sees the request |
| Token activity and claim script at the start of each workflow | One trusted intake that sets caller facts as declared workflow inputs |
| Claim names in scripts or in a configuration function | One mapping from claim to caller fact, kept by the .NET engineer; the workflow sees business names only |
| A role or scope read in a workflow | The policy on the endpoint |
| Per-party settings looked up in a script | A registry or decision table, read by the calling party |
| A rule on the caller inside a script or a settings object | A decision labelled as a question, with a business rejection as its "no" |
| The caller's token forwarded to another system | A connection for the process; the calling party passed as a business input where the other system needs it |
| Party or token carried in a state object | A typed input, passed only to the sub-processes that decide on it |

The first row is the one that forces the change. A converted workflow that depends on reading the token cannot get it, so this shape has to be reworked before the process can run.

## What the converter does

- A custom token activity has no counterpart unless you supply one. A workflow that uses it is reported.
- A script that reads request headers converts; the Authorization header is not there to read when it runs.
- A script that calls a configuration function is refused unless the host registers that function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- The converter does not create the intake, the inputs or the decisions.

## Plan items

| Item | Owner |
|---|---|
| List every place a workflow reads the token or the headers, with the fact it wanted | Process engineer |
| Agree the caller facts per process and add them to the access matrix | Process engineer, with a domain expert |
| Build the intake that authenticates and sets the facts; decide where it sits | .NET engineer |
| Write the mapping from the identity provider's claims to parties and roles | .NET engineer |
| Declare the facts as typed inputs and remove the token steps | Process engineer |
| Move per-party settings into a registry or decision table | Process engineer and .NET engineer |
| Rework each rule on the caller into a labelled decision with a rejection outcome | Process engineer, with a domain expert |
| Replace forwarded tokens by connections; rotate any credential that was stored in runs | .NET engineer, with operations |

A sound order is: the intake and one process first, end to end, because every other process reuses that intake. Do this before converting in bulk, since workflows that read the token will not run until it is done.
