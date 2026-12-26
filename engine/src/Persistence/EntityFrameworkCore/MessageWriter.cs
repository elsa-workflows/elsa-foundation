using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal static class MessageWriter
{
    /// <summary>
    /// Adds messages behind all others, and saves everything else that changed in <paramref name="engine"/>. A workflow gets its messages in the
    /// order of <paramref name="messages"/>.
    /// </summary>
    internal static async Task SaveAsync(KernelDb db, ActorFoundationDbContext engine, IReadOnlyList<StoredMessage> messages, CancellationToken token)
    {
        await EngineDialect.For(db).NumberAsync(engine, messages, token);
        engine.AddRange(messages);
        await engine.SaveChangesAsync(token);
    }
}
