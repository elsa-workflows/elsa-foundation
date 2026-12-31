using Elsa.AI.Core.Context;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Turns;

/// <summary>
/// Decides under current authority what a turn may disclose to the provider and which tools it may offer.
/// </summary>
internal sealed class AssistantTurnAdmission(
    IAssistantContextCollector contextCollector,
    IAssistantToolRegistry toolRegistry,
    IAssistantToolAuthorizer authorizer,
    IAssistantPolicyEvaluator policyEvaluator)
{
    /// <summary>
    /// Re-admits the transcript's recorded evidence under current authority within <paramref name="pass"/>: each distinct
    /// snapshot is admitted once however many recorded histories repeat it.
    /// </summary>
    public async Task<AssistantError?> AuthorizeHistoryAsync(AssistantSession session, IEnumerable<AssistantMessage> messages, AssistantAdmissionPass pass, CancellationToken token)
    {
        var protectedHistory = false;
        foreach (var message in messages)
        {
            token.ThrowIfCancellationRequested();
            if (message.Role == AssistantMessageRole.User && !message.HasDisclosureProvenance
                || message.Role == AssistantMessageRole.Tool && message.ToolResults.Count == 0)
                return new("assistant.history.provenance_unavailable", "Historical provider evidence has incomplete provenance. Start a fresh supported session.", 409);
            if (message.Role == AssistantMessageRole.Assistant && protectedHistory && !message.HasDisclosureProvenance && message.Context.Count == 0 && message.ToolResults.Count == 0)
                return new("assistant.history.provenance_unavailable", "Historical resource-derived text has no disclosure provenance. Start a fresh session.", 409);
            if (message.Role == AssistantMessageRole.Assistant)
            {
                var requiresHistory = protectedHistory || message.Context.Count > 0 || message.ToolResults.Count > 0;
                if (message.DisclosureHistory is null && requiresHistory || message.DisclosureHistory is not null && !AssistantDisclosureHistory.AssistantHistoryMatches(message))
                    return new("assistant.history.provenance_unavailable", "Historical assistant content has incomplete disclosure history. Start a fresh supported session.", 409);
            }
            if (message.DisclosureHistory is { } disclosures)
            {
                if (disclosures.Count > 0) protectedHistory = true;
                var historyError = await AuthorizeDisclosuresAsync(session, disclosures, pass, token);
                if (historyError is not null) return historyError;
            }
            if (message.Context.Count == 0 && message.ToolResults.Count == 0) continue;
            protectedHistory = true;
            var admitted = await AdmitAsync(session, message.Context, message.ToolResults, false, true, pass, token);
            if (!admitted.Succeeded) return admitted.Error;
        }
        return null;
    }

    public async Task<AssistantError?> AuthorizeDisclosuresAsync(AssistantSession session, IReadOnlyList<AssistantDisclosureSnapshot> history,
        AssistantAdmissionPass pass, CancellationToken token)
    {
        try
        {
            foreach (var snapshot in history)
            {
                var admitted = await AdmitAsync(session, snapshot.Context, snapshot.ToolResults, false, true, pass, token,
                    AssistantDisclosureHistory.Identity(snapshot));
                if (!admitted.Succeeded) return admitted.Error;
            }
            return null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (AssistantContributionException) { throw; }
        catch (Exception cause)
        {
            throw new AssistantContributionException($"Assistant disclosure 'authorize-history' for session '{session.Id}' could not be established.", cause);
        }
    }

    /// <summary>
    /// Asks the owning sources to admit one snapshot under current authority. Within <paramref name="pass"/> a snapshot
    /// already admitted with the same flags is not asked again; its admission is returned as obtained. <paramref name="identity"/>
    /// is the snapshot's known identity, computed here when absent.
    /// </summary>
    public async Task<AssistantResult<AssistantContextContribution>> AdmitAsync(AssistantSession session,
        IReadOnlyCollection<AssistantContextAttachment> context, IReadOnlyList<AssistantToolResult> results,
        bool continuation, bool historical, AssistantAdmissionPass pass, CancellationToken token, string? identity = null)
    {
        identity ??= AssistantDisclosureHistory.TryIdentity(context, results);
        if (pass.Find(identity, continuation, historical) is { } admitted) return admitted;
        return pass.Remember(identity, continuation, historical, await AdmitOnceAsync(session, context, results, continuation, historical, token));
    }

    private async Task<AssistantResult<AssistantContextContribution>> AdmitOnceAsync(AssistantSession session,
        IReadOnlyCollection<AssistantContextAttachment> context, IReadOnlyList<AssistantToolResult> results,
        bool continuation, bool historical, CancellationToken token)
    {
        try
        {
            // Every retained outcome is evaluated before an owner outage is reported: a definite refusal of any of them
            // (a provenance 409, a denial or a host policy refusal 403) wins over another outcome's unavailable owner.
            var outcomes = new List<AssistantError?>();
            foreach (var result in results)
            {
                var outcome = await AdmitRetainedOutcomeAsync(session, result, continuation, historical, token);
                outcomes.Add(outcome);
                if (outcome is { StatusCode: < 500 }) break;
            }
            if (AssistantRetainedOutcomeAdmission.Combine(outcomes) is { } refusal)
                return new(null, refusal);

            return await contextCollector.CollectAsync(session.Policy, new(session.Id, string.Empty, new Dictionary<string, string>())
            { Disclosure = new(session.Id, context, results.Where(x => x.Access is not null || x.Succeeded || x.Payload is not null || x.Receipt is not null).ToArray(), continuation) { IsHistorical = historical } }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (AssistantContributionException) { throw; }
        catch (Exception cause)
        {
            throw new AssistantContributionException($"Assistant disclosure 'admit-evidence' for session '{session.Id}' could not be established.", cause);
        }
    }

    /// <summary>One retained outcome's current disclosure decision: null when admitted, otherwise its refusal.</summary>
    private async Task<AssistantError?> AdmitRetainedOutcomeAsync(AssistantSession session, AssistantToolResult result, bool continuation, bool historical,
        CancellationToken token)
    {
        // Engine-created refusal text has no successful resource payload to disclose.
        if (!result.Succeeded && result.Payload is null && result.Receipt is null && result.Access is null) return null;
        var tool = await toolRegistry.FindAsync(result.ToolName, token);
        if (result.Access is not { } access || tool is null || access.ModuleId != tool.Descriptor.ModuleId
            || access.ContractVersion != tool.Descriptor.ContractVersion
            || string.IsNullOrEmpty(access.DisclosureSourceId) || access.DisclosureSourceId != tool.Descriptor.DisclosureSourceId
            || string.IsNullOrEmpty(access.InvocationId)
            || result.Receipt is { } receipt && (!AssistantInvocationIntegrity.SameTarget(receipt.Before, access.Target)
                || receipt.After.ModuleId != access.ModuleId || string.IsNullOrEmpty(receipt.After.ResourceType)
                || receipt.InvocationId != access.InvocationId))
            return new("assistant.result.provenance_unavailable", "The original installed result owner or contract is unavailable.", 409);
        // An engine lifecycle outcome (denied/refused/uncertain, no receipt) discloses no owner result
        // data, so withdrawn mutation authority cannot withhold it from its originating turn. It still
        // requires the owning module's current read/disclosure decision for exactly this outcome and target.
        bool allowed;
        AssistantError? outage = null;
        if (DefaultAssistantActionProposalExecutor.IsLifecycleResult(result, tool.Descriptor))
        {
            var owner = await contextCollector.CollectAsync(session.Policy, new(session.Id, string.Empty, new Dictionary<string, string>())
                { Disclosure = new(session.Id, [], [result], continuation) { IsHistorical = historical } }, token);
            // A collection that could not be established (5xx, such as an owner that could not decide) is not a denial.
            // It passes through unchanged, as on every other admission path, unless host policy refuses definitely.
            if (!owner.Succeeded && owner.Error is { StatusCode: >= 500 } unavailable) outage = unavailable;
            allowed = owner.Succeeded || outage is not null;
        }
        else allowed = (await authorizer.AuthorizeAsync(tool.Descriptor, session.ActorId, session.TenantId, access.Target, token)).Allowed;
        var policy = await policyEvaluator.EvaluateCapabilityAsync(session.Policy, tool.Descriptor.Name, token);
        if (!allowed || !policy.Allowed)
            return new("assistant.result.disclosure_denied", "Current authority or host policy withholds the retained outcome details. Its accepted effect remains recorded and will not be repeated.", 403);
        return outage;
    }

    public async Task<AssistantResult<IReadOnlyCollection<IAssistantTool>>> GetCurrentAdmittedToolsAsync(AssistantSession session,
        PreparedAssistantTurn prepared, AssistantMessage source, IReadOnlyList<AssistantToolResult> results, AssistantAdmissionPass pass, CancellationToken token)
    {
        if (prepared.IsContinuation) return AssistantResult<IReadOnlyCollection<IAssistantTool>>.Success([]);
        var current = await AdmitAsync(session, source.Context, results, false, false, pass, token);
        if (!current.Succeeded || current.Value is null)
            return new(null, current.Error ?? new("assistant.context.incomplete", "Current module tool admission is unavailable.", 409));
        // The current projection determines tool scopes/authority only. It does not replace the
        // exact checkpointed evidence sent to the provider or establish a new execution target.
        return AssistantResult<IReadOnlyCollection<IAssistantTool>>.Success(await GetAdmittedToolsAsync(session,
            prepared with { Context = current.Value.Attachments }, token));
    }

    public async Task<IReadOnlyCollection<IAssistantTool>> GetAdmittedToolsAsync(AssistantSession session, PreparedAssistantTurn prepared, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var tools = new List<IAssistantTool>();
        if (prepared.IsContinuation) return tools;
        var scopes = prepared.Context.SelectMany(x => x.AssistantScopes).ToHashSet(StringComparer.Ordinal);
        foreach (var tool in await toolRegistry.ListAsync(token))
        {
            var descriptor = tool.Descriptor;
            if (descriptor.AssistantScopes.Count > 0 && !descriptor.AssistantScopes.Any(scopes.Contains)) continue;
            if (!(await policyEvaluator.EvaluateCapabilityAsync(session.Policy, descriptor.Name, token)).Allowed) continue;
            var targets = prepared.Context.Where(x => x.ModuleId == descriptor.ModuleId && x.Target is not null)
                .Select(x => x.Target).Distinct().ToList();
            if (targets.Count == 0) targets.Add(null);
            foreach (var target in targets)
                if ((await AssistantToolAccess.AuthorizeAsync(tool, authorizer, session.ActorId, session.TenantId, target, token)).Allowed)
                {
                    // Availability is a preflight hint. Preparation/execution recheck the exact
                    // target; ordering a guidance attachment first cannot suppress a valid target.
                    tools.Add(tool);
                    break;
                }
        }
        return tools;
    }

    public static bool OriginalTargetsMissing(string moduleId, IReadOnlyCollection<AssistantContextAttachment> original,
        IReadOnlyCollection<AssistantContextAttachment> current)
    {
        var before = original.Where(x => x.ModuleId == moduleId && x.Target is not null).Select(x => x.Target).ToArray();
        var after = current.Where(x => x.ModuleId == moduleId && x.Target is not null).Select(x => x.Target).ToArray();
        // Authorized detail may add targets without moving the operation's original binding.
        return before.Any(x => !after.Any(y => AssistantInvocationIntegrity.SameTarget(x, y)));
    }

    public static bool SameContextBindings(IReadOnlyCollection<AssistantContextAttachment> left,
        IReadOnlyCollection<AssistantContextAttachment> right)
    {
        static AssistantContextAttachment[] Ordered(IReadOnlyCollection<AssistantContextAttachment> attachments) => attachments
            .OrderBy(item => item.ContributorId, StringComparer.Ordinal).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
        static object[] Envelopes(IEnumerable<AssistantContextAttachment> attachments) => attachments.Select(item => new
        {
            item.Id, item.Source, item.SourceId, item.ContributorId, item.ModuleId, item.ContentType,
            item.SchemaVersion, item.Origin, item.Client, item.Sensitivity,
            AssistantScopes = item.AssistantScopes.Distinct(StringComparer.Ordinal).OrderBy(scope => scope, StringComparer.Ordinal).ToArray()
        }).Cast<object>().ToArray();
        var before = Ordered(left);
        var after = Ordered(right);
        // Targets use the same canonical identity as preparation/receipts; presentation labels
        // and routes, like opaque summaries/content/references, do not retarget the operation.
        return before.Length == after.Length && before.Zip(after).All(pair => AssistantInvocationIntegrity.SameTarget(pair.First.Target, pair.Second.Target))
            && AssistantInvocationIntegrity.Digest(Envelopes(before)) == AssistantInvocationIntegrity.Digest(Envelopes(after));
    }
}
