namespace Elsa.Actors.Durable;

/// <summary>Where the worker released an emitted item relative to its own store operation. For test observation.</summary>
internal enum ReplyRelease { BeforeCommit, AfterCommit, WriteFree, EphemeralWriteFree }
