using Elsa.AI.Core.Storage;

namespace Elsa.AI.Core.Sessions;

/// <summary>
/// One planned transition of a session aggregate: its result, the record write that makes it durable (none for a
/// refusal or a no-op), and the in-memory change applied only after that write succeeded.
/// </summary>
internal readonly record struct AssistantSessionTransition<T>(T Result, AssistantSessionRecordWrite? Write = null, Action? Apply = null);
