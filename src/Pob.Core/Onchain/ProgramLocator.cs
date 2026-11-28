using Pob.Core.Compact;
using Pob.Core.Keys;

namespace Pob.Core.Onchain;

/// <summary>Finds a program in a registry from its published keys, without scanning events.</summary>
public static class ProgramLocator
{
    /// <summary>
    /// Tries every pair of fintech key and bank key. A bank's onchain id is the hash of its first key, and published keys are never removed.
    /// </summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.ChainProgram"/> unless exactly one program is found.</exception>
    public static async Task<OnchainProgram> FindAsync(IRegistryReader reader, string programId, Jwks fintechKeys, Jwks bankKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(fintechKeys);
        ArgumentNullException.ThrowIfNull(bankKeys);
        var found = new List<OnchainProgram>();
        foreach (var fintech in fintechKeys.Keys)
        {
            foreach (var bank in bankKeys.Keys)
            {
                var id = Hex.Encode(ChainMessages.RegistryId(programId, fintech, ChainMessages.BankId(bank)));
                if (await reader.FindProgramAsync(id, cancellationToken).ConfigureAwait(false) is { } program)
                {
                    found.Add(program);
                }
            }
        }
        return found.Count switch
        {
            1 => found[0],
            0 => throw new PobException(ErrorCodes.ChainProgram, $"Program {programId} is not registered with the published keys."),
            _ => throw new PobException(ErrorCodes.ChainProgram, $"Program {programId} is registered more than once with the published keys."),
        };
    }
}
