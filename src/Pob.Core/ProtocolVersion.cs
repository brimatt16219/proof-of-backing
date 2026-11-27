namespace Pob.Core;

/// <summary>
/// Protocol and implementation version identifiers.
/// </summary>
public static class ProtocolVersion
{
    /// <summary>
    /// The protocol version carried in the <c>v</c> field of every PoB object.
    /// </summary>
    public const string Current = "pob/0.1";

    /// <summary>
    /// The identifier the .NET verifier writes into the <c>verifier</c> field of a verification report.
    /// </summary>
    public const string DotnetVerifier = "pob-dotnet/0.1.0";
}
