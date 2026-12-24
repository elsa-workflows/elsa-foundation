using System.Reflection;
using Kernel.EntityFramework;
using Kernel.Store.Conformance;
using Microsoft.EntityFrameworkCore;

namespace Kernel.Ef.Conformance;

internal static class ProviderBaselineChecks
{
    internal static async Task RunAsync(EfProvider provider, bool definitions)
    {
        const int partitionCount = 2;
        const string instance = "0/provider-baseline";
        const string state = """{"step":"waiting"}""";
        const string journal = """["waiting"]""";
        var leaseDuration = TimeSpan.FromSeconds(30);
        await using var fixture = (EfProvider.Provided)await provider.CreateAsync(partitionCount, new());
        var store = fixture.Store;
        var lease = await store.TakeAsync(0, "provider-baseline", leaseDuration)
            ?? throw new InvalidOperationException("The new store did not grant partition ownership.");
        var checkpoint = Make.Row(instance, 1, state);
        var result = await store.CommitAsync(new(0, lease.Epoch, lease.Position, leaseDuration, false,
            [Make.Turn(instance, checkpoint, journal: journal)], [], []));
        if (!result.Landed)
            throw new InvalidOperationException("The initial checkpoint did not commit.");

        // A second run is replaced and deleted. The journal check below reads only the first run.
        const string replaced = "0/provider-baseline-replaced";
        foreach (var turn in new[]
        {
            Make.Turn(replaced, Make.Row(replaced, 1, state), journal: null),
            Make.Turn(replaced, Make.Row(replaced, 2, state), expected: 1, journal: null),
            Make.Delete(replaced, 2)
        })
        {
            result = await store.CommitAsync(new(0, lease.Epoch, lease.Position + 1, leaseDuration, false, [turn], [], []));
            if (!result.Landed)
                throw new InvalidOperationException("An ordinary update or delete did not commit.");
        }
        if ((await store.LoadAsync([replaced])).Count != 0)
            throw new InvalidOperationException("The deleted run is still stored.");

        await fixture.Reopen!(partitionCount);
        var reopened = fixture.NewClient();
        if ((await reopened.LoadAsync([instance])).Single() != checkpoint)
            throw new InvalidOperationException("The reopened store did not read the committed checkpoint.");
        if ((await reopened.ReadJournalOfAsync(0, instance, 0)).Single() != new JournalRow(0, 1, instance, 1, journal))
            throw new InvalidOperationException("The reopened store did not read the committed journal entry.");

        await using var db = fixture.CreateContext();
        await db.Database.OpenConnectionAsync();
        var connection = db.Database.GetDbConnection();
        var driver = connection.GetType().Assembly;
        var driverVersion = driver.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? driver.GetName().Version?.ToString();
        Console.WriteLine($"{provider.Name}. Engine {connection.ServerVersion}. Driver {driver.GetName().Name} {driverVersion}.");
        Console.WriteLine($"Store {db.RequiredFormat}. Initialized {partitionCount} partitions, committed a checkpoint, and reopened the same checkpoint and journal.");

        if (definitions)
            await CheckDefinitionsAsync(provider.Engine, fixture, db, partitionCount, leaseDuration);
    }

    private static async Task CheckDefinitionsAsync(string engine, EfProvider.Provided fixture, KernelDb db, int partitionCount, TimeSpan leaseDuration)
    {
        var marker = await db.StoreVersions.SingleAsync(row => row.Id == StoreDefinitionsRevision.MarkerId);
        var expectedEngine = engine == "sqlserver" ? 3 : 4;
        var expected = $"{expectedEngine}/1/0";
        if (StoreDefinitionsRevision.Stamp(marker) != expected)
            throw new InvalidOperationException($"The fresh store did not install definitions {expected}.");

        marker.StoreSchema = expectedEngine == 3 ? 4 : 3;
        await db.SaveChangesAsync();
        await VerifyRefusalAsync("wrong provider");
        marker.StoreSchema = expectedEngine;
        marker.MessageProtocol++;
        await db.SaveChangesAsync();
        await VerifyRefusalAsync("wrong revision");
        db.StoreVersions.Remove(marker);
        await db.SaveChangesAsync();
        await VerifyRefusalAsync("missing marker");
        Console.WriteLine($"Definitions {expected}. Cold reopen and ownership acquisition refused a wrong provider, wrong revision, or missing definitions marker.");

        async Task VerifyRefusalAsync(string mismatch)
        {
            var protocol = await db.StoreVersions.AsNoTracking().SingleAsync(row => row.Id == StoreVersionEntity.MarkerId);
            if (protocol.Format != db.RequiredFormat)
                throw new InvalidOperationException($"The {mismatch} fixture changed the ordinary protocol marker.");

            await ExpectStoreFormatRefusalAsync(() => fixture.Reopen!(partitionCount), $"cold reopen with {mismatch}");
            await ExpectStoreFormatRefusalAsync(
                async () => { await fixture.NewClient().TakeAsync(1, "definitions-check", leaseDuration); },
                $"ownership acquisition with {mismatch}");

            var partition = await db.Partitions.AsNoTracking().SingleAsync(row => row.Id == 1);
            if (partition.Owner is not null || partition.Epoch != 0)
                throw new InvalidOperationException($"Ownership acquisition with {mismatch} changed the partition.");
        }
    }

    private static async Task ExpectStoreFormatRefusalAsync(Func<Task> operation, string description)
    {
        try
        {
            await operation();
        }
        catch (StoreFormatException)
        {
            return;
        }
        throw new InvalidOperationException($"Expected a store format refusal for {description}.");
    }
}
