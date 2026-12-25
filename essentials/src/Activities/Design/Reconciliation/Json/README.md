# Elsa.Activities.Design.Reconciliation.Json

A reconciliation **source** (§2.6.1 DI-source pattern) that reads a JSON file holding an array of
activity-version reconciliation models and contributes one catalog row per element. It plugs into the
universal reconciliation lifecycle owned by `Elsa.Activities.Design.Reconciliation` without depending
on that feature project — it references only `…Reconciliation.Core` (for the
`IActivityReconciliationSource` contract + model) and `Elsa.Serialization.Core` (for the shared
`IPayloadSerializer`).

## When to use this vs. the CLR source

The CLR source (`…Reconciliation.Clr`) derives everything structurally from runtime assemblies and
deliberately leaves author-facing UI metadata (`DisplayName`, `Description`) null — a runtime assembly
is not allowed to dictate design-time UI. This JSON source is the opposite end: the file is
**author-authored design-time data**, so it may carry whatever UI metadata the author wants
(`displayName`, `category`, `description`, …) with **no restrictions**. It is the right choice for a
verbose, UI-driven definition of an activity-version catalog.

## Single file or an ordered set

Configure **exactly one** of:

- `FilePath` — the one-file shorthand for the common case; or
- `Files` — an ordered set, each tagged with an `Order`. The source reads them in ascending `Order` and
  concatenates the results, so an author can stage dependencies first: e.g. put the plain activities
  authors depend on in `Order: 1` and entries that reference those versions in `Order: 2`, and the earlier
  file is reconciled into the catalog before the later one. Provider-compiled content that depends on other
  activity versions (such as an `elsa.activity-graph` composite) cannot yet be published from a source; see
  below.

The feature validates this at registration: it throws if **both** are set, if **neither** is set, or if
`SourceId` is empty. `SourceId` is required (a multi-file source has no single natural path to derive
identity from), and validation lives in the feature — not in a property getter on the source.

## What this feature provides

- **`JsonActivityReconciliationSource`** — `IActivityReconciliationSource` with `SourceKind => "Json"`.
  Its `Read` reads either the single `FilePath` or every `Files` entry in ascending `Order` and returns
  the concatenated models. `SourceId` is the configured `JsonReconciliationOptions.SourceId`. An entry
  may declare an input `isSensitive`, but an entry whose input declares `isCredential` fails the read with
  `InvalidActivityCatalogJsonException`, naming the file, the activity and the input, because nothing here can check
  that the input could be bound to a secret reference; CLR reconciliation checks that for
  `[ActivityInput(IsCredential = true)]`.
- **`JsonActivityCatalogReader`** (`IJsonActivityCatalogReader`) — reads the file text and deserializes
  it into `ActivityVersionReconciliationModel[]` via the shared `IPayloadSerializer` (so casing/naming
  conventions match the rest of the system). A missing or malformed file raises a domain-scoped
  `InvalidActivityCatalogJsonException` carrying the file path (§2.23.5) — never a raw IO/JSON fault.
- **`JsonActivityCatalogWriter`** (`IJsonActivityCatalogWriter`) — writes `ActivityVersionReconciliationModel`s as
  the top-level array the reader reads, through the same `IPayloadSerializer`, so the format has one owner and
  read(write(x)) = x; an opaque `descriptor` is written back verbatim. The file is indented
  with `\n` line endings, UTF-8 without a byte order mark, and the same models always give the same bytes. The
  feature does not register it: export tooling, such as the Elsa 3 migration CLI (spec 1237), registers it. IO
  faults are not wrapped.
- **`JsonActivityReconciliationFeature`** — `IShellFeature` that registers the options plus the reader
  and the source, each against its contract so an inheriting feature can replace one in isolation
  (§2.5). `ConfigureServices` is `virtual`; the options instance is the only singleton (an
  application-wide static value), everything else is scoped (§2.5.1). It does **not** derive from the
  reconciliation feature.

## How the descriptor is handled

Each entry carries explicit stable `providerKey`/`providerSchemaVersion` and
`consumerKey`/`consumerSchemaVersion` pairs plus arbitrary JSON `descriptor` payload. The model's
`Descriptor` is typed `object`, so the serializer binds it to a raw `JsonElement` rather than a concrete
CLR descriptor type. Reconciliation preserves the identity fields and payload verbatim; only the
runtime consumer registered for the key/schema materializes it.

When the Publishing API bridge is installed, an entry whose `providerKey` a registered activity template
provider compiler owns (for example `elsa.activity-graph`) is validated and compiled by that provider, as Studio
content is, and a version it refuses is skipped with its diagnostics recorded; it is not published as a
single-node root. Entries for keys no compiler owns keep the single-node root.

Provider content that uses other activity versions, such as a Graph composite whose nodes name installed activities or other
composites by exact version id, publishes with one dependency edge per occurrence, as Studio content does. The order
entries appear in does not matter: a version refused because a version it uses is not yet published is tried again
later in the same pass, in rounds, for as long as a round publishes something more, and only versions still refused at
the end are recorded and logged. A version that uses an unknown, inactive or foreign version is refused with the
template compiler's `activity.dependency.*` diagnostic naming that version; versions that use each other are refused.

## Registration

Compose the feature alongside `ActivitiesDesignReconciliationFeature`; the universal
`CollectActivityVersions` handler discovers the source from DI:

Single file:

```csharp
shell.AddFeature(new JsonActivityReconciliationFeature
{
    Options =
    {
        SourceId = "my-activity-catalog",
        FilePath = "/path/to/activity-catalog.json",
    }
});
```

Ordered set (staged dependencies):

```csharp
shell.AddFeature(new JsonActivityReconciliationFeature
{
    Options =
    {
        SourceId = "my-activity-catalog",
        Files =
        [
            new JsonActivityReconciliationFileOption(Order: 1, FilePath: "/path/to/primitives.json"),
            new JsonActivityReconciliationFileOption(Order: 2, FilePath: "/path/to/workflows.json"),
        ],
    }
});
```

## Example JSON

```json
[
  {
    "version": "1.2.3",
    "activityTypeKey": "Acme.SendReminder",
    "displayName": "Send reminder",
    "category": "Communication",
    "description": "Reminds a customer of an open invoice.",
    "providerKey": "elsa.activity-graph",
    "providerSchemaVersion": "1",
    "consumerKey": "elsa.graph-activity",
    "consumerSchemaVersion": "1",
    "descriptor": {
      "rootActivity": {
        "nodeId": "body",
        "activityVersionId": "<version id of the activity to run>",
        "inputs": [],
        "outputs": []
      },
      "variables": [],
      "outputMappings": [],
      "outcomeMappings": []
    },
    "inputs": [],
    "outputs": [],
    "designFacets": [
      {
        "kind": "elsa.outcomes",
        "schemaVersion": "1",
        "payload": { "ports": [{ "referenceKey": "done", "name": "Done", "type": "outcome" }] }
      }
    ]
  }
]
```

## Options

- **`JsonReconciliationOptions.FilePath`** — the single-file shorthand. Mutually exclusive with `Files`.
- **`JsonReconciliationOptions.Files`** — the ordered set of JSON files read for reconciliation models.
  Each is a `JsonActivityReconciliationFileOption(int Order, string FilePath)`; files are read in
  ascending `Order` and their models concatenated. Mutually exclusive with `FilePath`.
- **`JsonReconciliationOptions.SourceId`** — the source identity recorded on every contributed row.
  Required.

The feature rejects an invalid composition (both file options set, neither set, or empty `SourceId`) at
registration with an `InvalidOperationException`.

## Constitutional basis

§2.6.1 (DI-source pattern), §2.5 / §2.5.1 (contract registration, scoped-by-default lifetimes),
§2.23.5 (domain-scoped faults).
