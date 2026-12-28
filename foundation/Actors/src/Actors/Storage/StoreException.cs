namespace Elsa.Actors.Storage;

public enum Failure
{
    Unknown,    // the outcome is not known: reset
    Transient,  // it did not happen and may be tried again as it is: a deadlock victim, SQLITE_BUSY
    Definite,   // it did not happen and never will: a value too long, a constraint
    WindowExpired, // the entire transaction rolled back and its time-dependent decisions must be reconsidered
}

public class StoreException(Failure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public Failure Failure => failure;
}

/// <summary>The process cannot read the durable store's format.</summary>
public sealed class StoreFormatException(string message, Exception? inner = null) :
    StoreException(Failure.Definite, message, inner);
