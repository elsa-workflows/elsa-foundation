using System.Reflection;
using System.Text.Json.Nodes;

namespace Kernel.Native;

internal sealed partial class Burst
{
    private static Exception AuthoredCause(Exception error)
    {
        while (error is TargetInvocationException { InnerException: { } inner }) error = inner;
        return error;
    }
    private bool HandlesAuthoredFault(Frame frame, Exception error) => NativeInterventions.Policy(_s) >= 5 && frame.RecoveryInputs is not null &&
        !(AuthoredCause(error) is OperationCanceledException && cancellationToken.IsCancellationRequested);

    private static Transition AuthoredFault(Exception error)
    {
        var cause = AuthoredCause(error);
        var message = cause.GetType().FullName + ": " + cause.Message;
        return new(TransitionKind.Fault, Fault: new ActivityFault("exception", message[..Math.Min(message.Length, 2048)]));
    }

    /// <param name="reread">True when a started step reads its inputs again (a resume): the null rule applied at its start.</param>
    private ActivityBase? CreateActivity(Frame frame, Node node, JsonObject? pinned, IScope scope, bool reread = false)
    {
        // Binding evaluation and material/scope validation are intentionally outside the authored catch.
        if (pinned is null) return Hydrator.Create(node, b => Evaluate(b, scope), _wf.DefaultOnNull, target => Warn(frame, NullDefaulted(target)),
            reread ? (target, used) => Warn(frame, NullReread(target, used)) : null);
        try { return Hydrator.Create(node, pinned); }
        catch (Exception error) when (HandlesAuthoredFault(frame, error))
        { Fail(frame, AuthoredFault(error).Fault!); return null; }
    }

    private async ValueTask<Transition> InvokeAuthored(Frame frame, Func<ValueTask<Transition>> invoke)
    {
        try { return await invoke(); }
        catch (Exception error) when (HandlesAuthoredFault(frame, error)) { return AuthoredFault(error); }
    }
}
