namespace Pob.Core;

/// <summary>
/// The single exception type thrown by PoB code for protocol, format and arithmetic errors.
/// </summary>
/// <remarks>
/// <see cref="Code"/> is a stable identifier from <see cref="ErrorCodes"/> that matches the check catalog,
/// so callers can map failures to report entries without parsing messages.
/// </remarks>
public sealed class PobException : Exception
{
    /// <summary>Creates an exception with a stable error code and a readable message.</summary>
    public PobException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>Creates an exception with a stable error code, a readable message and the underlying cause.</summary>
    public PobException(string code, string message, Exception innerException)
        : base(message, innerException)
    {
        Code = code;
    }

    /// <summary>Creates an exception with the generic <see cref="ErrorCodes.Internal"/> code.</summary>
    public PobException()
        : this(ErrorCodes.Internal, "Internal error.")
    {
    }

    /// <summary>Creates an exception with the generic <see cref="ErrorCodes.Internal"/> code.</summary>
    public PobException(string message)
        : this(ErrorCodes.Internal, message)
    {
    }

    /// <summary>Creates an exception with the generic <see cref="ErrorCodes.Internal"/> code.</summary>
    public PobException(string message, Exception innerException)
        : this(ErrorCodes.Internal, message, innerException)
    {
    }

    /// <summary>The stable error code.</summary>
    public string Code { get; }
}
