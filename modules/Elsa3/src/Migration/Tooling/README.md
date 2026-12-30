# Elsa 3 workflows migration tooling

The pipeline of the Elsa 3 workflows migration CLI ([spec 1237](../../../../../specs/1237-elsa3-migration-cli/spec.md)).
It test-migrates an Elsa 3 export on the composition of the [Elsa 3 migration host](../../../../../hosts/src/Elsa.Migration.Host/README.md),
writes a redacted report, and writes the published result as a `migrated/` folder the host loads. The console project
[`Elsa3.Migration.Cli`](../../../../../hosts/src/Elsa3.Migration.Cli) is its only caller
and ships this library in its tool package.

## Commands

Install the .NET tool. The [Essentials image](../../../../../docker/profiles/essentials/converted-workflows.md) loads
what it writes:

```bash
dotnet tool install Elsa3.Migration.Cli --global --prerelease \
  --add-source https://f.feedz.io/elsa-workflows/elsa-4/nuget/index.json
```

```bash
elsa3-migration workflows inventory <export> [--out <dir>] [--all-versions] [--source-time-zone <iana-zone>] [--source-http-timeout <time>] [--also-as-workflow <id>]...
elsa3-migration workflows assess <export> [--out <dir>] [--all-versions] [--source-time-zone <iana-zone>] [--source-http-timeout <time>] [--also-as-workflow <id>]...
```

In a clone, `dotnet run --project hosts/src/Elsa3.Migration.Cli --` runs the same commands.

- `<export>` is an Elsa 3 export: a folder, searched recursively for `*.json`, or a `.zip`.
- `--out` defaults to `elsa3-migration-out` in the current directory. Only `report.json`, `report.html` and
  `migrated/` are replaced, and they are replaced as a whole: the run writes them to a hidden `.staging-<guid>` folder
  inside `--out` and moves them into place last.
- `--all-versions` converts every version. Without it, each definition converts its latest published version (its
  latest version when none is published), plus every version a reusable reference pins.
- `--source-time-zone <iana-zone>` (for example `Europe/Amsterdam`) is the Elsa 3 server's time zone. Elsa 3 evaluated
  local date and time in its server's zone; Elsa 4 evaluates in UTC, so without this option the converter refuses a
  script that parses date text without an offset. With it, the converter writes that zone into the converted code
  (date interpretation `SourceTimeZone`). It is a converter setting: it applies to this run only, the migration host
  never sees it, and the report records it as `options.sourceTimeZone`. An ID that is not an IANA zone exits 2.
- `--source-http-timeout <time>` (for example `00:01:40`) is how long the Elsa 3 server's HTTP client waited for an
  answer: 100 seconds, .NET's default, unless the server set another. The export does not hold it, and Elsa 4 waits 60
  seconds, so without this option the converter refuses a workflow that sends HTTP requests. With it, each converted
  request keeps that time-out. It applies to this run only, and the report records it as `options.sourceHttpTimeout`. A
  time that is not above zero and at most one day exits 2.
- `--also-as-workflow <id>` names, by definition id, a reusable workflow that other workflows also start by that id. It
  migrates to its activity and to [a workflow with the same id](../../Mapping/README.md#a-reusable-workflow-that-is-also-started-by-its-id)
  that runs the activity. Repeat the option for each one. An id the export has no reusable workflow for stops the import
  with `ELS3-REUSABLE-ALSO-AS-WORKFLOW-UNKNOWN`. In the report, `exportedTo` names the workflow's file; the activity is in
  `activities.json` as always. The report records the ids as `options.alsoAsWorkflow`.

Exit codes: `0` the report has no Must fix or Reconsider finding, `1` it has, `2` the run was refused, `3` it stopped on
an unexpected error, `130` it was cancelled. On `0` and `1`
the last line printed is the output path, after a line with the number of [suspected secrets](#suspected-secrets); on `2`
standard error carries one line,
`elsa3-migration: refused: <reason>: <sentence>`. The reasons and the report format are the contracts in
[contracts/cli.md](../../../../../specs/1237-elsa3-migration-cli/contracts/cli.md) and
[report.schema.json](report.schema.json).

| | `inventory` | `assess` |
|---|---|---|
| The host's `appsettings*.json`, `shells.json`, `shells.Development.json` | yes | yes |
| The Elsa 3 addition list, [`elsa3-migration.features.json`](../../../../../hosts/src/Elsa3.Migration.Cli/elsa3-migration.features.json) | yes | yes |
| The host's local sources: `shells.Local.json`, its user secrets, environment variables | no | yes |

Neither command takes the command line's arguments into the host's configuration, nor reads `appsettings.json` from
the current directory.

## Suspected secrets

Every run also searches the export for secrets and lists the fields that appear to hold one under `suspectedSecrets` in
the report. Each entry names the workflow, its version, the activity, the field, its path and the kind of finding. It
never holds the value, a part of it or a hash of it.

**No findings does not prove that the export holds no secret.** Secrets are recognised by name and by format only.
A password in a variable called `x`, one put together from pieces, one that is encoded, one in a sentence, or one
that follows a quote inside a regular expression is not found. Review scripts, URLs and request bodies by hand too.
A finding can also be a false alarm.

**The report still prints names**: of workflows, activities, activity types, variables and expression languages, workflow
definition ids, and the names of functions and variables that scripts use. A secret that is used as a name, or typed
into a script without quotes, can be printed with them, so read the report before you share it.

- It searches every version in the export, also those the run does not convert, and a definition that cannot be
  converted. A file that is not valid JSON or holds no workflow definition is not searched; `inputFindings` lists it.
- It searches activity inputs (URLs, headers and request bodies included), scripts and expressions, variables, default
  values, descriptions and metadata.

| `kind` | What was found |
|---|---|
| `named-value` | A fixed value named after a credential, such as `password`, `client_secret`, `Authorization` or `AccountKey`: an input, a variable, a header, or a name in a body, query string, connection string or script. |
| `url-login` | A URL with a user name and password in it. |
| `authorization-value` | A fixed `Bearer` or `Basic` value. |
| `private-key` | A private key in PEM form. |
| `known-format` | A value in the format of a well-known token, such as a JSON Web Token, an AWS access key or a GitHub token. |

A suspected secret does not change the exit code or a definition's bucket: the definition can still convert. Replace the
secret at its source first. It stays readable in older versions, exports, databases and backups, so taking it out
of the workflow is not enough. In Elsa 4, keep it in a secret, and for HTTP requests in a connection.

Share `report.json` or `report.html` only. The `migrated/` folder beside them holds the converted workflows with their values.

## Your own features (`assess`)

This needs a clone, because your features are compiled into the CLI.

1. Add your Elsa 4 feature project as a project reference of `hosts/src/Elsa.Migration.Host/Elsa.Migration.Host.csproj`.
   The CLI references the host, so your project is part of the CLI's build and its features are found the way the host
   finds them.
2. List the feature, with any settings it needs, in the host's git-ignored `shells.Local.json` or its user secrets.
3. Run `workflows assess`. A listed feature no project provides, or a feature that throws while the shell is composed,
   refuses the run with `composition-failed`, naming the feature.

The CLI composes in process, so you can set a breakpoint in your feature and debug the CLI.

## The database rule

The run never touches the host's database. Every EF module of the composition, the Elsa 3 import ledger included, uses
one in-memory SQLite database named for the run (`file:elsa3-migration-<guid>`, shared cache), so the import ledger and
the design stores commit in one transaction. The run holds the database open until it ends, then disposes it. Each
connection setting of the host is replaced for the run, which the report records as `run.persistenceOverridden`. The
empty reconciliation inputs and the file-system lock folder live in a temporary folder the run deletes, so nothing but
the output folder outlives a run.

The shell is composed on a generic host that is never started: its shell initializers run, the Tasks feature runs its
startup tasks only (`StartupTasksOnly`), and no web server, background task, recurring task, trigger or workflow
execution starts. Data Protection is replaced with an ephemeral key ring.

## Redaction

The report names identities only: definition ids and names, version ids, codes, paths, node ids, feature names and
component names (activity types, function names, variable types, storage drivers). It never copies a literal, a script,
a variable value or a setting value (`report.redacted` is always `true`), except in the Elsa 4 message of a publish
finding (below):

- converter messages are written without input text;
- a code the converter does not own (an Elsa 4 publication code, for example) gets the code table's fixed text instead
  of its message;
- publish findings are the exception: a publication diagnostic and a compilation refusal carry Elsa 4's own message,
  because that message is what says why publication failed (spec Q14). A compilation refusal's leading code
  (`VF-ACT-014: …`) is the finding's code; without one the code is `ELS3-MIGRATION-COMPILE-REFUSED`.
  Where a data reference refusal names a reusable activity by its Elsa 4 definition id, the finding names the Elsa 3
  reusable workflow it was imported from instead (`reusable workflow 'AcmeBuilder' (definition 'acme-builder')`);
- on a definition with a [suspected secret](#suspected-secrets) that message is left out too, because it can quote a part of
  a script. So is the converter's message about an undeclared name in a script that sits in a field for a credential, where
  that name can be the credential itself;
- skips and run-level refusals are reported by their codes, never by their cause or exception message;
- `run.settingKeys` lists the keys under the host's shell section and `ConnectionStrings`, never their values.

## Layout

| File | Role |
|---|---|
| `Elsa3MigrationRun.cs` | The pipeline the CLI calls: read, select, compose, import, export, report, swap. |
| `MigrationComposition.cs` | The host's composition in process, with the run-override layer. |
| `Elsa3MigrationImportRunFeature.cs` | The shell feature the addition list enables: the shared import run, the catalog writers, and the recording decoration of the compiler registry. |
| `GraphPublishDiagnostics.cs` | Keeps the graph provider's own diagnostics of a refused reusable body, so the report locates the step, and their guidance. |
| `Elsa3NodePaths.cs` | The Elsa 3 JSON path of each node, for a finding that names a node and no path. |
| `ExportInputReader.cs`, `VersionSelection.cs`, `MissingTargetDetector.cs` | Input, version selection and missing dispatch targets. |
| `MigratedExporter.cs` | Writes `migrated/` from the published versions. |
| `Elsa3MigrationCodeTable.cs` | Remedy, component kind, routine flag and fixed text of every code. |
| `SuspectedSecretScanner.cs` | Finds the fields that appear to hold a secret, by the rules that [draft validation](../../../../Workflows/src/Design/Validations/Elsa.Workflows.Design.Validations/README.md#suspected-secrets) uses too. |
| `Report/` | The report model, builder, JSON and the offline HTML page. |
| `OutputSwap.cs` | Writes `--out` as a whole. |
