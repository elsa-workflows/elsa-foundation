using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Kernel.EntityFramework;

internal static class MessageWriter
{
    /// <summary>
    /// Adds messages behind all others, and saves everything else that changed in <paramref name="engine"/>. A workflow gets its messages in the
    /// order of <paramref name="messages"/>.
    /// </summary>
    internal static async Task SaveAsync(KernelDb db, ActorFoundationDbContext engine, IReadOnlyList<StoredMessage> messages, CancellationToken token)
    {
        await EngineDialect.For(db).NumberAsync(engine, messages, token);
        // EF writes the rows of one save in any order. So a second message to the same workflow waits for the next save.
        var saves = messages.GroupBy(message => message.Target).SelectMany(inbox => inbox.Select((message, place) => (message, place)))
            .GroupBy(item => item.place, item => item.message);
        foreach (var save in saves)
        {
            engine.AddRange(save);
            await engine.SaveChangesAsync(token);
        }
        // What is left has no message, such as the end of a cascade.
        await engine.SaveChangesAsync(token);
    }
}
