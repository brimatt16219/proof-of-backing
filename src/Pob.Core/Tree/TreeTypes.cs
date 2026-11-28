namespace Pob.Core.Tree;

/// <summary>What a tree is bound to: one program on one day.</summary>
/// <param name="ProgramId">The program id.</param>
/// <param name="AsOf">The exact <c>as_of</c> text from the statement. A different spelling of the same instant gives different salts.</param>
public sealed record TreeContext(string ProgramId, string AsOf);

/// <summary>One customer in the ledger snapshot.</summary>
/// <param name="CustomerRef">The fintech's private account identifier.</param>
/// <param name="Balance">The balance in minor units; negative means overdrawn.</param>
public sealed record LedgerEntry(string CustomerRef, long Balance);

/// <summary>The public commitment to a day's balances.</summary>
/// <param name="RootHash">The root hash, 32 bytes.</param>
/// <param name="RootSum">The total of all positive balances.</param>
/// <param name="TreeSize">The padded number of leaves, a power of two.</param>
public sealed record TreeCommitment(ReadOnlyMemory<byte> RootHash, Amount RootSum, int TreeSize);

/// <summary>One sibling on the way from a leaf to the root.</summary>
/// <param name="Hash">The sibling hash, 32 bytes.</param>
/// <param name="Sum">The sibling sum.</param>
public sealed record PathStep(ReadOnlyMemory<byte> Hash, Amount Sum);

/// <summary>The tree part of an inclusion proof (spec section 4).</summary>
/// <param name="Account">The account commitment, 32 bytes.</param>
/// <param name="Salt">The customer's daily salt, 32 bytes.</param>
/// <param name="Balance">The committed balance; 0 when overdrawn.</param>
/// <param name="LeafIndex">The position of the leaf in the sorted tree.</param>
/// <param name="Path">Siblings from the leaf level up to just below the root.</param>
public sealed record InclusionPath(
    ReadOnlyMemory<byte> Account,
    ReadOnlyMemory<byte> Salt,
    Amount Balance,
    int LeafIndex,
    IReadOnlyList<PathStep> Path);
