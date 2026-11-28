using Pob.Core.Compact;
using Pob.Core.Formats;

namespace Pob.Core.Onchain;

/// <summary>A program as the registry stores it.</summary>
/// <param name="RegistryId">The onchain id, hex.</param>
/// <param name="ProgramKey">The program key, hex.</param>
/// <param name="FintechKeyThumbprint">The fintech key's thumbprint.</param>
/// <param name="BankId">The onchain bank id, hex.</param>
/// <param name="BankKeyThumbprint">The bank's current key's thumbprint.</param>
/// <param name="Policy">The policy.</param>
/// <param name="FboKeys">The FBO keys, hex, ascending.</param>
/// <param name="Count">The number of accepted statements.</param>
public sealed record OnchainProgram(
    string RegistryId,
    string ProgramKey,
    string FintechKeyThumbprint,
    string BankId,
    string BankKeyThumbprint,
    Policy Policy,
    IReadOnlyList<string> FboKeys,
    long Count);

/// <summary>An accepted statement as the registry stores it.</summary>
/// <param name="Seq">The sequence number.</param>
/// <param name="Digest">The compact digest, hex.</param>
/// <param name="RootHash">The root hash, hex.</param>
/// <param name="RootSum">The root sum.</param>
/// <param name="TreeSize">The tree size.</param>
/// <param name="AsOfUnix">The cutoff in Unix seconds.</param>
/// <param name="PostedAtUnix">The block time of the post in Unix seconds.</param>
/// <param name="CoverageBps">The capped coverage.</param>
/// <param name="Status">The status.</param>
public sealed record OnchainStatement(
    long Seq,
    string Digest,
    string RootHash,
    Amount RootSum,
    long TreeSize,
    ulong AsOfUnix,
    ulong PostedAtUnix,
    int CoverageBps,
    StatementStatus Status);

/// <summary>Reads the registry. Implementations only make the calls a verifier asks for.</summary>
public interface IRegistryReader
{
    /// <summary>Reads a program, or returns null when it is not registered.</summary>
    Task<OnchainProgram?> FindProgramAsync(string registryId, CancellationToken cancellationToken);

    /// <summary>Reads an accepted statement, or returns null. With <paramref name="finalized"/> only final blocks count.</summary>
    Task<OnchainStatement?> FindStatementAsync(string registryId, long seq, bool finalized, CancellationToken cancellationToken);
}
