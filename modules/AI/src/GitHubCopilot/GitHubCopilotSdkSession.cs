using System.Runtime.CompilerServices;
using System.Threading.Channels;
using GitHub.Copilot;

namespace Elsa.AI.GitHubCopilot;

internal sealed class GitHubCopilotSdkSession(CopilotSession session) : IGitHubCopilotSession
{
    public string SessionId => session.SessionId;

    public string? WorkspacePath => session.WorkspacePath;

    public async IAsyncEnumerable<GitHubCopilotStreamEvent> SendAsync(string prompt, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateUnbounded<GitHubCopilotStreamEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        using var subscription = session.On<SessionEvent>(evt => OnSessionEvent(evt, channel.Writer));
        await using var cancellationRegistration = cancellationToken.Register(static state =>
        {
            var tuple = (Tuple<CopilotSession, ChannelWriter<GitHubCopilotStreamEvent>>)state!;
            _ = tuple.Item1.AbortAsync(CancellationToken.None);
            tuple.Item2.TryComplete();
        }, Tuple.Create(session, channel.Writer));

        try
        {
            await session.SendAsync(new MessageOptions { Prompt = prompt }, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            channel.Writer.TryWrite(new(GitHubCopilotStreamEventKind.Error, ErrorCode: "assistant.provider.github_copilot.send_failed", ErrorMessage: ex.Message));
            channel.Writer.TryComplete();
        }

        await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
            yield return item;
    }

    public ValueTask DisposeAsync() => session.DisposeAsync();

    private static void OnSessionEvent(SessionEvent evt, ChannelWriter<GitHubCopilotStreamEvent> writer)
    {
        switch (evt)
        {
            case SessionStartEvent:
                writer.TryWrite(new(GitHubCopilotStreamEventKind.Started));
                break;
            case AssistantMessageDeltaEvent delta:
                writer.TryWrite(new(GitHubCopilotStreamEventKind.MessageDelta, delta.Data.DeltaContent));
                break;
            case ToolExecutionStartEvent start:
                writer.TryWrite(new(GitHubCopilotStreamEventKind.ToolExecutionStarted, ToolCallId: start.Data.ToolCallId, ToolName: start.Data.ToolName));
                break;
            case ToolExecutionCompleteEvent complete:
                writer.TryWrite(new(GitHubCopilotStreamEventKind.ToolExecutionCompleted, ToolCallId: complete.Data.ToolCallId, Success: complete.Data.Success, ErrorMessage: complete.Data.Error?.ToString()));
                break;
            case SessionErrorEvent error:
                writer.TryWrite(new(GitHubCopilotStreamEventKind.Error, ErrorCode: "assistant.provider.github_copilot.sdk_error", ErrorMessage: error.Data.Message));
                writer.TryComplete();
                break;
            case SessionIdleEvent:
                writer.TryWrite(new(GitHubCopilotStreamEventKind.Completed));
                writer.TryComplete();
                break;
        }
    }
}
