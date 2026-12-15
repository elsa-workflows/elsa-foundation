using System.Text.Json;
using Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>Delivers module event keys inside the tenant selected by the shell.</summary>
internal sealed class KernelWorkflowEvents(KernelShellRuntime runtime, Contract.BoundScope tenant, ActivityKeyRegistry keys)
    : IWorkflowEvents
{
    public async ValueTask PublishAsync(string key, JsonElement? payload, PublishOptions options, CancellationToken cancellationToken = default)
    {
        RequireRegistered(key);
        ArgumentNullException.ThrowIfNull(options);
        var ingress = await runtime.IngressAsync(cancellationToken);
        var admission = await ingress.SendAsync(tenant, new Contract.Target.Event(key), options.EventId, Contract.Kinds.Event,
            payload?.GetRawText(), new(KeepFor: options.KeepFor), cancellationToken);
        if (admission.Outcome == Contract.AdmissionOutcome.Refused)
            throw new InvalidOperationException($"The runtime refused the event publication ({admission.Reason}).");
    }

    public ValueTask<EventReply> RequestAsync(string key, JsonElement? payload, RequestOptions options, CancellationToken cancellationToken = default)
    {
        RequireRegistered(key);
        throw new NotSupportedException("The selected ingress does not support a single-receiver module request.");
    }

    private void RequireRegistered(string key)
    {
        if (keys.Find(key) is null)
            throw new ArgumentException("The event key must use a registered namespace and fit within 1,024 UTF-8 bytes.", nameof(key));
    }
}
