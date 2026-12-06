namespace KvStore;

/// <summary>
/// A user-facing command error. Its message is printed to STDOUT as-is
/// (for example <c>ERR wrong number of arguments for 'get'</c>).
/// </summary>
public sealed class CommandException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="CommandException"/> class.</summary>
    public CommandException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CommandException"/> class.</summary>
    public CommandException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CommandException"/> class.</summary>
    public CommandException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
