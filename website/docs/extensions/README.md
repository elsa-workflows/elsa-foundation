# Optional modules

Optional modules add capabilities to an Elsa server, for example the JavaScript and Liquid expression editors, structured logs, OpenTelemetry diagnostics, and the dashboard. They live in the `modules/` folder of the Foundation repository. The JavaScript engine itself lives in `foundation/Expressions/src`.

A host only gets a module when its composition includes it: a module being in the repository does not mean every host enables it.

- [Extension module overview](https://github.com/elsa-workflows/elsa-foundation/blob/main/modules/README.md): the current source layout and module boundary rules.
- [Extension-point index](https://github.com/elsa-workflows/elsa-foundation/blob/main/EXTENSION_POINTS.md): the documented places where you can replace a default or contribute your own implementation.
- [Elsa glossary](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/glossary/elsa.md): framework terminology.

> *Good to know:* these links describe the current development branch. Check your Elsa version and your host's composition before relying on a module or extension point.

## Write an activity

An activity is a C# class that derives from `Activity<TResult>`. Its public properties with a public setter are its inputs, and it needs no attributes. You can also make many activities from data, such as an API description, with an `IActivitySource`. The [guide for .NET apps](https://github.com/elsa-workflows/elsa-foundation/blob/main/hosts/src/Hosting/Elsa.Hosting/README.md#write-a-workflow) shows both.

## Find Elsa 4 preview packages for a custom activity

For a standalone activity like `SampleLeaf`, reference the `Elsa.Activities.Core` package and add `using Elsa.Activities;`. For the test, also reference the `Elsa.Activities.Testing` package and add `using Elsa.Activities.Testing;`.

For `dotnet restore`, add the [Foundation preview feed](https://f.feedz.io/elsa-workflows/elsa-4/nuget/index.json) to your NuGet sources and keep NuGet.org enabled. If your project uses NuGet package source mapping, map both packages and their Elsa dependencies to the preview feed.

Open [published-versions.json](https://github.com/elsa-workflows/elsa-foundation/blob/publish-state/published-versions.json) and look up each `package_id` under `packages`. Read the latest recorded preview `version` and `commit` from the same entry.

After an interrupted publish, the record can point to a later commit for the same version. To find the exact source commit, open the downloaded `.nupkg` as a ZIP file and read the `commit` attribute of the `<repository>` element in the `.nuspec` file.

The record retains older entries, so a package's `commit` can differ from `last_publish_commit`. The record doesn't tell you which versions have been tested together in your host.

For an example pinned to one preview commit, see the [`SampleLeaf` activity](https://github.com/elsa-workflows/elsa-foundation/blob/9390403b043603ecf15117eeb640aa8d2a188fda/essentials/tests/Activities/Contracts/Tests/ActivityConformanceTests.cs#L274-L279) and [the test that checks its result](https://github.com/elsa-workflows/elsa-foundation/blob/9390403b043603ecf15117eeb640aa8d2a188fda/essentials/tests/Activities/Contracts/Tests/ActivityConformanceTests.cs#L7-L22). If your package was built from a different commit, check the source at that commit.

### Check a keyed wait

[`SampleWait`](https://github.com/elsa-workflows/elsa-foundation/blob/9390403b043603ecf15117eeb640aa8d2a188fda/essentials/tests/Activities/Contracts/Tests/ActivityConformanceTests.cs#L281-L298) derives from `StatefulActivity<string, ResumeState, string>`. It keeps its starting value in state and suspends with `Wait.On("sample:resume", "stamp")`. The [wait test](https://github.com/elsa-workflows/elsa-foundation/blob/9390403b043603ecf15117eeb640aa8d2a188fda/essentials/tests/Activities/Contracts/Tests/ActivityConformanceTests.cs#L40-L53) uses `ActivityConformance.Check` to start the activity with `"first"`, check the event key and match stamp, then call `run.ResumeAsync` directly with `"second"`. The activity returns `"first:second"`.

Because `SampleWait` uses state version 2, the check also requires a callback to use state migrated from version 1. The test migrates `"previous"`, resumes with `"next"` and expects `"previous:next"`.

This checks the activity in isolation. It doesn't test how a host routes events, persists state or recovers after a restart.

### Check registration in a service scope

The [registration test](https://github.com/elsa-workflows/elsa-foundation/blob/9390403b043603ecf15117eeb640aa8d2a188fda/essentials/tests/Activities/Contracts/Tests/ActivityRegistryTests.cs#L56-L87) calls `AddActivity<Invoice>` and resolves `IActivityRegistry` from a service scope. It looks up the activity by type and version with `registry.Find("Acme.Invoice", "1.1.0")`. Here the lookup returns the `1.2.0` registration, which creates two distinct instances that share the scoped `InvoiceSequence`.

The Elsa packages bring in `Microsoft.Extensions.DependencyInjection.Abstractions`. To call `BuildServiceProvider` in a plain console project, reference the `Microsoft.Extensions.DependencyInjection` package and add `using Microsoft.Extensions.DependencyInjection;`.

### Check event key ownership

The invoice test sets `KeyPrefix` with `UsesKeys` but doesn't register the namespace. For a [waiting activity](https://github.com/elsa-workflows/elsa-foundation/blob/9390403b043603ecf15117eeb640aa8d2a188fda/essentials/tests/Workflows/Runtime/KernelHost/Tests/InstalledActivityTests.cs#L33-L44), call `AddActivityKeys` once for the module's prefix and `UsesKeys` on each activity that uses it.

The conformance test's `SampleWait` is private. Use your own `SampleWait` class with `[Activity("Acme.SampleWait")]` and `Wait.On("sample:resume", "stamp")`.

```csharp
using System;
using System.Linq;
using Elsa.Activities;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddActivityKeys("sample");
services.AddActivity<SampleWait>(activity => activity.UsesKeys("sample"));

using var provider = services.BuildServiceProvider(validateScopes: true);
using var scope = provider.CreateScope();
var registry = scope.ServiceProvider.GetRequiredService<IActivityRegistry>();
var registration = registry.All.Single(); // Only SampleWait is registered here.
var keys = scope.ServiceProvider.GetRequiredService<ActivityKeyRegistry>();
var owner = keys.FindOwned("sample:resume", registration.KeyPrefix);
Console.WriteLine(owner?.Prefix ?? "unowned");
```

This prints `sample`. If you omit `AddActivityKeys`, leave out the `UsesKeys` callback or change the key to `Sample:resume`, [`FindOwned`](https://github.com/elsa-workflows/elsa-foundation/blob/9390403b043603ecf15117eeb640aa8d2a188fda/essentials/src/Activities/Contracts/ActivityKeyRegistry.cs#L36-L39) returns `null` and the program prints `unowned`.

`sample:other` also passes. The check tells you which namespace the activity can use. It doesn't tell you which wait would receive the event.

---

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/extensions/README.md).
