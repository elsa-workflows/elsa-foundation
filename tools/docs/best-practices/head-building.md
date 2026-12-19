# Building capabilities

This page is for the platform team: the people who build the building blocks that workflow engineers use. Today the platform team builds them in .NET. [Extending the toolbox](../best-practices/extending-the-toolbox.md) explains the same building blocks for the workflow engineer. It tells what they are, when you need one and how to ask for it. This page tells how to build them well, and what each page of the [best-practices guide](../best-practices/README.md) asks for.

## What you can build

| Kind | Use it for | How |
|---|---|---|
| Activity | One technical capability with typed inputs, a typed result and declared outcomes | A class based on `Activity<TResult>`, with `[Activity]`, `[ActivityInput]` and `[Version]`. A shell feature of the package registers each activity with `AddActivity<T>()` or a `RuntimeActivityRegistration`, and `shells.json` composes the feature. Then the host shows it in the toolbox and runs it |
| Connector activity | An activity that calls another system | The connector template (`dotnet new elsa-connector`), based on `ConnectorActivity<TResult>`. It declares its connection with `[ActivityConnection]` and applies it with `ApplyConnectionAsync` before it sends. Add a shell feature that registers the activity. The test project uses `ConnectorHarness` with in-memory connections and secrets |
| Connection | The address and credentials of a system, by name | A named connection in the host, of the right type, with its credentials in a secret store |
| Host function | A named value or a small pure function for JavaScript expressions and Run JavaScript, such as a setting | A host function declaration under a namespace prefix. It takes and returns plain data |
| Script library | Shared functions that workflow engineers call from expressions | A file of functions registered under a namespace in the host's settings |
| Pick list | A fixed set of valid values on an input, such as product codes or connection names | Options on the activity input, or an options provider when the list comes from data |
| Decision activity | A decision that a decision table cannot hold | An activity whose outcomes are the business answers |
| Undo activity | The reverse of an activity that writes | A second activity, designed together with the first |
| Permission | A business permission that a role holds and that an endpoint refers to | A permission registered with the host. Roles hold permissions |

## Rules for every activity you build

1. **Name it after what the business gets.** For example, "Get policy", not "Run query".
2. **Take business values as inputs.** No address, no credential, no name of a system. Put the common inputs in the `Essential` tier and the rest in `Optional` or `Setting`.
3. **Declare the answers the business acts on as outcomes.** Translate codes into names inside the activity.
4. **Report a failure as a fault** with a stable code, a category and a clear message. Do not return a success flag.
5. **Return a typed result** with the fields that the process uses. If the answer comes from a configurable source, include the name and the version of that source. A rule set or a service with versions is such a source. The workflow can then record them.
6. **Make a repeat harmless.** Use the operation key that the host gives the activity. Then a step that runs again after the host stops unexpectedly does not write twice. Write "safe to repeat" in the description of the activity, because the canvas does not show it.
7. **Keep its contract stable.** A published workflow uses the newest installed version of the activity with the same major number. Within a major version, do not remove or rename an input, output or outcome. Do not add an outcome and do not change a meaning. A change that breaks the contract gets a new major version. The old major version stays installed while workflows and their runs use it. See [Keep the contracts a workflow depends on stable](../best-practices/keep-contracts-stable.md).
8. **Release tests with it.** A workflow engineer cannot debug your activity.

## What the default host does not run yet

The default host refuses to publish a workflow with an installed activity that no composed feature registers, or that waits. An installed activity that runs in the background, or that has a connection or credential input, runs. Its connection or secret resolves only when the host composes connections and secret resolution. An installed activity with child activities runs if it derives from `CompositeActivity` and you register it with `AddActivity`. It must run in the turn, and it must not have a connection or credential input. The pages of the best-practices guide describe these activities in their designed form. They mark the capability *Not yet run by the default host*.

## What each page asks of you

The tables below come from the "Building blocks" section of every page. Each table links to the page that explains why.

