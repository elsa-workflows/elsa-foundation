using System.Data.Common;
using Kernel.EntityFramework;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Kernel.Native.Run;

internal static partial class PlaybackChecks
{
    /// <summary>
    /// Replaces the PostgreSQL schema after a playback read pinned its tables and before it reads the anchor. The read must refuse
    /// the replacement, although it holds the same rows. Stop the owner first: the schema is away while this runs.
    /// </summary>
    private static async Task CheckReplacedSourceAsync(DbContextOptions<KernelDb> options, Func<DbContextOptions<KernelDb>, KernelDb> open,
        string tenant, string run, ActorPlaybackQuery anchored, CancellationToken token)
    {
        var intact = await new EfStore(() => open(options), postgres: true).ReadRootPlaybackAsync(tenant, run, anchored, token);
        Require(intact is { Availability: ActorPlaybackAvailability.Available, Items.Count: > 0 }, "the anchored playback read works on its own tables");

        await using var observer = open(options);
        await observer.Database.ExecuteSqlRawAsync("""
            CREATE SCHEMA playback_replacement;
            CREATE TABLE playback_replacement."KernelStoreVersions" AS TABLE public."KernelStoreVersions";
            CREATE TABLE playback_replacement."FoundationJournalPlayback" AS TABLE public."FoundationJournalPlayback";
            """, token);
        var swap = new PlaybackSchemaSwap(ct => observer.Database.ExecuteSqlRawAsync("""
            ALTER SCHEMA public RENAME TO playback_departed;
            ALTER SCHEMA playback_replacement RENAME TO public;
            """, ct));
        string? refusal = null;
        try
        {
            var intercepted = new DbContextOptionsBuilder<KernelDb>(options).AddInterceptors(swap).Options;
            await new EfStore(() => open(intercepted), postgres: true).ReadRootPlaybackAsync(tenant, run, anchored, token);
        }
        catch (StoreFormatException error) { refusal = error.Message; }
        finally
        {
            // A cancelled read must not leave the schemas swapped.
            using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (swap.Completed)
                await observer.Database.ExecuteSqlRawAsync("""
                    ALTER SCHEMA public RENAME TO playback_replacement;
                    ALTER SCHEMA playback_departed RENAME TO public;
                    """, restore.Token);
            await observer.Database.ExecuteSqlRawAsync("DROP SCHEMA playback_replacement CASCADE", restore.Token);
        }
        Require(swap.Completed && refusal == "The playback read changed its physical source.",
            "a playback read refuses tables that were replaced after it pinned them");
    }

    private sealed class PlaybackSchemaSwap(Func<CancellationToken, Task> replace) : DbCommandInterceptor
    {
        internal bool Completed { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!Completed && command.CommandText.Contains("/* playback exact anchor */", StringComparison.Ordinal))
            {
                await replace(cancellationToken);
                Completed = true;
            }
            return result;
        }
    }
}
