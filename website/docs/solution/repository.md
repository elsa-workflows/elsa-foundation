# The repository of an Elsa 4 solution

An Elsa 4 solution is what an organisation builds on Elsa: its own features, the composition of its host, its settings and, if it keeps them as files, its workflows. This page describes the repository that holds it. The platform team sets it up and keeps it clean. Workflow engineers receive it ready to use.

The repository holds the real software resources of the solution and nothing else. `shells.json` is the composition, and the composition in the repository is the one that is tested and the one that runs.

## What Elsa 4 gives you

- The Foundation host image (`elsaworkflows/elsa-foundation-host`) compiles in no feature. Every feature, from Elsa or your own, arrives as a package from a feed.
- The host reads its settings from `/app/appsettings.json` and the composition of its shells from `/app/shells.json`, each with an optional overlay per environment. Environment variables and command-line arguments take precedence over both.
- Feeds are declared in the settings: a directory of packages or a remote NuGet feed, with pinned versions. See [Elsa.Foundation.Host package feeds](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/foundation-host-feeds.md).
- Workflow definitions kept as JSON files are imported and published when the host starts, from a mounted folder, with the JSON workflow reconciliation feature.
- `/health/ready` answers when every shell is active and every file-based definition is imported.

So the solution is a small set of files. The host image does the rest.

## The layout

```text
features/            your own features, one package each
tests/               the tests of everything in this repository
workflows/           optional: workflow definitions kept as files
pipelines/           build, test and release
docs/                what this solution adds to Elsa
.agents/skills/      skills for AI assistants
appsettings.json     host settings: feeds, packages, your own settings
shells.json          the composition: which features each shell enables
docker-compose.yml   runs the host with exactly these files
```

| Path | Holds | Does not hold |
|---|---|---|
| `features/` | Your features: activities, connector activities, host functions, pick lists, permissions. One project per package. See [Building capabilities](../best-practices/building-capabilities.md) | Copies of Elsa code, generated output |
| `tests/` | Unit tests of your features, tests of every workflow, and the integration tests you agreed on. See [Testing an Elsa 4 solution](testing.md) | Test workflows mixed into `workflows/` |
| `workflows/` | Workflow, reusable activity and decision definitions kept as files, deployed when the host starts | Exports made by hand that nobody keeps up to date |
| `pipelines/` | The pipeline definitions that build, test, package and release the solution | Loose scripts that one person runs |
| `docs/` | What this solution adds: its building blocks, its agreements with other systems, its decisions | Copies of Elsa documentation, reports and notes of AI sessions |
| `.agents/skills/` | Skills your AI assistants use, derived from the Elsa documentation for what this solution needs | Copies of whole guides |
| `appsettings.json` | Host settings: feeds and pinned package versions, logging, your own settings | Secrets |
| `shells.json` | The shells and the features each one enables, from Elsa and your own, with their settings | Secrets, a second composition for a demo |
| `docker-compose.yml` | The Foundation host image with this repository's settings, composition, features and workflows | A different composition from the one in `shells.json` |

## Why this layout

- **A snapshot proves something.** When the repository holds the composition, the features and their tests, a tagged commit shows that exactly this composition passed exactly these tests.
- **Everything that runs can be reviewed.** Settings, composition and workflows change through the same review as code.
- **People and AI assistants find what matters.** A small repository with fixed places is read quickly. A repository full of stray scripts and notes is read wrongly.
- **Elsa documents Elsa.** Copies of its documentation go out of date. Your `docs/` holds only what Elsa cannot know.

## Rules

1. **Only real software resources.** A file belongs in the repository when the solution needs it to build, test, run or be understood. Scripts, notes and reports that served one session are removed when the session ends.
2. **One composition.** `shells.json` decides which features run. There is no second composition for tests or demos. An environment overlay changes settings, not the set of features.
3. **No secrets in the repository.** Secrets come from environment variables or a secret store, which take precedence over the files.
4. **Pinned versions.** The packages in `appsettings.json` and the image tag in `docker-compose.yml` are exact versions, so that a commit names exactly what runs.
5. **Every feature is a package with tests.** Each project in `features/` builds one package and has its tests in `tests/`.
6. **Workflows as files, or one clear owner.** When workflows are kept in `workflows/`, the files are the source and the host imports them. When workflows are kept only in Studio, `docs/` says so, and their tests still live in `tests/`.
7. **Documentation that only this solution can give.** `docs/` explains the building blocks this solution provides, its agreements with other systems and its decisions. For everything else it links to the Elsa documentation.
8. **Skills derived, not copied.** A skill in `.agents/skills/` takes what it needs from the Elsa documentation and names the pages it rests on, so that it can be checked when they change.

## Setting it up

1. Create the repository with the folders and files above. Leave out `workflows/` if workflows are kept in Studio.
2. Choose the Foundation host image and pin its tag in `docker-compose.yml`. Mount `appsettings.json` as `/app/appsettings.json` and `shells.json` as `/app/shells.json`.
3. In `appsettings.json`, declare the feeds under `Nuplane:Setup:Feeds`: the Elsa feed with pinned versions, and the feed that receives the packages your pipeline builds from `features/`.
4. In `shells.json`, list the Elsa features your processes need and your own features, with their settings. Start from a published profile, such as Essentials, and remove what you do not use.
5. If you keep workflows as files, mount `workflows/` into the container and enable `JsonWorkflowReconciliation` in `shells.json` with `FolderPath` set to the mounted folder and `PublishOnReconcile` on. Pin the definition id in every file.
6. Put the build, the tests and the release in `pipelines/`. The pipeline builds the packages, starts the host with `docker-compose.yml`, waits for `/health/ready`, runs the tests and releases only when they pass.
7. Write in `docs/` what a newcomer needs: which building blocks this solution provides, which systems it talks to, and where its workflows are kept.
8. Review the repository regularly. Remove files that no build, test, run or reader needs.

Running and debugging the solution on a developer's machine is not covered here yet.

## Checks

- [ ] The repository root holds only `features/`, `tests/`, `pipelines/`, `docs/`, `.agents/`, `appsettings.json`, `shells.json`, `docker-compose.yml`, and `workflows/` when workflows are kept as files.
- [ ] There is exactly one `shells.json`, and `docker-compose.yml` mounts it.
- [ ] `docker-compose.yml` names the host image with a pinned tag.
- [ ] Every package in `appsettings.json` has a pinned version.
- [ ] No secret is in any file of the repository.
- [ ] Every project in `features/` has tests in `tests/`.
- [ ] `docs/` contains no copy of Elsa documentation.
- [ ] Every skill in `.agents/skills/` names the Elsa pages it rests on.
- [ ] The release pipeline releases only after the tests pass against the composition in `shells.json`.
