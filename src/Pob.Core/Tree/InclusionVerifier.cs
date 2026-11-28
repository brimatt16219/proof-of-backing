using System.Numerics;

namespace Pob.Core.Tree;

/// <summary>
/// Checks that a customer's balance is inside a tree commitment (spec section 3, "Inclusion proof verification", steps 1 to 5).
/// </summary>
public static class InclusionVerifier
{
    /// <summary>
    /// Checks a proof against a commitment. Returns null when valid, otherwise the failing error code.
    /// </summary>
    /// <param name="proof">The proof.</param>
    /// <param name="programId">The program id from the statement.</param>
    /// <param name="customerRef">The customer's own identifier, from the app and never from the proof.</param>
    /// <param name="commitment">The commitment from the signed statement.</param>
    public static string? Check(InclusionPath proof, string programId, string customerRef, TreeCommitment commitment)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(commitment);

        if (!proof.Account.Span.SequenceEqual(TreeHash.Account(programId, customerRef)))
        {
            return ErrorCodes.ProofAccount;
        }
        if (proof.Salt.Length != TreeHash.Size || commitment.RootHash.Length != TreeHash.Size || proof.Path.Any(p => p.Hash.Length != TreeHash.Size))
        {
            return ErrorCodes.TreeFormat;
        }
        if (!BitOperations.IsPow2(commitment.TreeSize) || proof.Path.Count != BitOperations.Log2((uint)commitment.TreeSize))
        {
            return ErrorCodes.ProofPathLength;
        }
        if (proof.LeafIndex < 0 || proof.LeafIndex >= commitment.TreeSize)
        {
            return ErrorCodes.ProofLeafIndex;
        }

        Span<byte> hash = TreeHash.CustomerLeaf(proof.Salt.Span, proof.Account.Span, proof.Balance);
        var sum = proof.Balance;
        var index = proof.LeafIndex;
        foreach (var step in proof.Path)
        {
            if (!Amount.TryAdd(sum, step.Sum, out var parentSum))
            {
                return ErrorCodes.ProofOverflow;
            }
            if ((index & 1) == 0)
            {
                TreeHash.Node(hash, sum, step.Hash.Span, step.Sum, hash);
            }
            else
            {
                TreeHash.Node(step.Hash.Span, step.Sum, hash, sum, hash);
            }
            sum = parentSum;
            index >>= 1;
        }
        return hash.SequenceEqual(commitment.RootHash.Span) && sum == commitment.RootSum ? null : ErrorCodes.ProofRootMatch;
    }
}
