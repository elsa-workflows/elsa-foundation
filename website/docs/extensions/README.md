# Optional modules

Optional modules add capabilities to an Elsa server, for example the JavaScript and Liquid expression editors, structured logs, OpenTelemetry diagnostics, the dashboard and the Extension Builder. They live in the `extensions/` folder of the Foundation repository. The JavaScript engine itself lives in `essentials/src/Expressions`.

A host only gets a module when its composition includes it: a module being in the repository does not mean every host enables it.

- [Extension module overview](https://github.com/elsa-workflows/elsa-foundation/blob/main/extensions/README.md): the current source layout and module boundary rules.
- [Extension-point index](https://github.com/elsa-workflows/elsa-foundation/blob/main/EXTENSION_POINTS.md): the documented places where you can replace a default or contribute your own implementation.
- [Elsa glossary](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/glossary/elsa.md): framework terminology.

> *Good to know:* these links describe the current development branch. Check your Elsa version and your host's composition before relying on a module or extension point.

## Find Elsa 4 preview packages for a custom activity

For a standalone activity like `SampleLeaf`, reference the `Elsa.Activities.Contracts` package and add `using Elsa.Activities;`. For the test, also reference the `Elsa.Activities.Testing` package and add `using Elsa.Activities.Testing;`.

For `dotnet restore`, add the [Foundation preview feed](https://f.feedz.io/elsa-workflows/elsa-4/nuget/index.json) to your NuGet sources and keep NuGet.org enabled. If your project uses NuGet package source mapping, map both packages and their Elsa dependencies to the preview feed.

Open [published-versions.json](https://github.com/elsa-workflows/elsa-foundation/blob/publish-state/published-versions.json) and look up each `package_id` under `packages`. Read the latest recorded preview `version` and `commit` from the same entry.

After an interrupted publish, the record can point to a later commit for the same version. To find the exact source commit, open the downloaded `.nupkg` as a ZIP file and read the `commit` attribute of the `<repository>` element in the `.nuspec` file.

The record retains older entries, so a package's `commit` can differ from `last_publish_commit`. The record doesn't tell you which versions have been tested together in your host.

For an example pinned to one preview commit, see the [`SampleLeaf` activity](https://github.com/elsa-workflows/elsa-foundation/blob/9390403b043603ecf15117eeb640aa8d2a188fda/essentials/tests/Activities/Contracts/Tests/ActivityConformanceTests.cs#L274-L279) and [the test that checks its result](https://github.com/elsa-workflows/elsa-foundation/blob/9390403b043603ecf15117eeb640aa8d2a188fda/essentials/tests/Activities/Contracts/Tests/ActivityConformanceTests.cs#L7-L22). If your package was built from a different commit, check the source at that commit.

---

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/extensions/README.md).
