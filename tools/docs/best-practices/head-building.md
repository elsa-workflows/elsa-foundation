# Building capabilities

This page is for the platform team: the people who build the building blocks that workflow engineers use. Today that work is done in .NET. [Extending the toolbox](../best-practices/extending-the-toolbox.md) explains the same building blocks from the workflow engineer's side: what they are, when you need one and how to ask for it. This page says how to build them well, and what each page of the [best-practices guide](../best-practices/README.md) asks for.

## What you can build

| Kind | Use it for | How |
|---|---|---|
| Activity | One technical capability with typed inputs, a typed result and declared outcomes | A class based on `Activity<TResult>`, with `[Activity]`, `[ActivityInput]` and `[Version]`. Activities in a loaded assembly are discovered and appear in the toolbox |
| Connector activity | An activity that calls another system | The connector template (`dotnet new elsa-connector`), based on `ConnectorActivity<TResult>`. It declares its connection with `[ActivityConnection]` and applies it with `ApplyConnectionAsync` before it sends. The test project uses `ConnectorHarness` with in-memory connections and secrets |
| Connection | The address and credentials of a system, by name | A named connection in the host, of the right type, with its credentials in a secret store |
| Host function | A named value or a small pure function for expressions, such as a setting | A host function declaration under a namespace prefix. It takes and returns plain data |
| Script library | Shared functions that workflow engineers call from expressions | A file of functions registered under a namespace in the host's settings |
| Pick list | A fixed set of valid values on an input, such as product codes or connection names | Options on the activity input, or an options provider when the list comes from data |
| Decision activity | A decision that a decision table cannot hold | An activity whose outcomes are the business answers |
| Undo activity | The reverse of an activity that writes | A second activity, designed together with the first |
| Permission | A business permission that an endpoint, a user task or a role refers to | Registered with the host; roles hold permissions |

## Rules for every activity you build

1. **Name it after what the business gets.** For example, "Get policy", not "Run query".
2. **Take business values as inputs.** No address, no credential, no name of a system. Put the common inputs in the `Essential` tier and the rest in `Optional` or `Setting`.
3. **Declare the answers the business acts on as outcomes.** Translate codes into names inside the activity.
4. **Report a failure as a fault** with a stable code, a category and a clear message. Do not return a success flag.
5. **Return a typed result** with the fields the process uses. Where the answer comes from a configurable source, such as a rule set or a service with versions, include the name and version of what answered, so that it can be recorded.
6. **Make a repeat harmless.** Use the operation key the engine gives the activity, so that a step that runs again after a crash does not write twice. Say "safe to repeat" in the activity's description, because the canvas does not show it.
7. **Keep its contract stable.** A published workflow uses the newest installed version of the activity with the same major number. Within a major version: no removed or renamed input, output or outcome, no new outcome and no changed meaning. A breaking change gets a new major version, and the old major stays installed while workflows and their runs use it. See [Keep the contracts a workflow depends on stable](../best-practices/keep-contracts-stable.md).
8. **Ship tests with it.** A workflow engineer cannot debug your activity.

## What the default host does not run yet

The default host refuses to publish a workflow with an installed activity that waits. An installed activity that runs in the background, or that has a connection or credential input, runs. An installed activity with child activities runs when it derives from `CompositeActivity` and is registered with `AddActivity`. The pages of the best-practices guide describe such activities as designed and mark the capability *Not yet run by the default host*.

## What each page asks of you

The tables below are taken from the "Building blocks" section of every page. Each links to the page that explains why.

