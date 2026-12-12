using Native = Kernel.Native;

namespace Elsa.Activities.Scripting.Activities;

public sealed partial class RunJavaScript
{
    private const string ScriptKey = "script";
    private const string ArgumentsKey = "arguments";

    bool Native.IScopedRegisteredLeaf.ReadsInput(string key) =>
        key is ScriptKey or ArgumentsKey or PossibleOutcomesInputKey;

    ValueTask<Native.Transition> Native.IScopedRegisteredLeaf.ExecuteAsync(Native.NativeHostedCall call,
        IServiceProvider services, string? admittedConnectionTenant, CancellationToken cancellationToken) =>
        Native.NativeScriptInvocation.RunAsync(call.Inputs[ScriptKey], call.Inputs[ArgumentsKey], call.Inputs[PossibleOutcomesInputKey],
            call.ScriptEvaluator, call.ScriptState, call.UndefinedAsNull, designerResult: true, cancellationToken);
}
