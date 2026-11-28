namespace Pob.Core.Compact;

/// <summary>
/// The status byte in a statement digest (spec section 6). INVALID statements are never posted, so it has no value here.
/// </summary>
public enum StatementStatus
{
    /// <summary>No status. Not valid in a digest.</summary>
    None = 0,

    /// <summary>PASS.</summary>
    Pass = 1,

    /// <summary>WARN.</summary>
    Warn = 2,

    /// <summary>FAIL.</summary>
    Fail = 3,
}
