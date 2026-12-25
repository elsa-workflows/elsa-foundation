using System.Text;
using static Kernel.Foundation.Hosting.RootAdmissionWire;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal static partial class RootEventAdmission
{
    internal static Task EnqueueRetainedLiveAsync(KernelDb db, MessageEntity message, long until, CancellationToken token) =>
        LiveEventStatements.For(db).EnqueueAsync(db, [message], until, token);

    private static RootAdmissionRefused FanoutFull() => new(Contract.RefusalReason.InboxFull, TimeSpan.FromSeconds(1));
}
