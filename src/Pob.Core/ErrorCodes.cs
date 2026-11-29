namespace Pob.Core;

/// <summary>
/// Stable error codes for low-level primitives. Report check ids build on these (see the check catalog).
/// </summary>
public static class ErrorCodes
{
    /// <summary>Unexpected internal failure.</summary>
    public const string Internal = "internal";

    /// <summary>A command line or file name given by the user cannot be used.</summary>
    public const string Usage = "usage";

    /// <summary>An amount string is not a canonical decimal in the range 0 to 2^62 - 1.</summary>
    public const string FormatAmount = "format.amount";

    /// <summary>An amount addition or subtraction left the range 0 to 2^62 - 1.</summary>
    public const string AmountOverflow = "amount.overflow";

    /// <summary>Hex text is not lowercase or has the wrong length.</summary>
    public const string FormatHex = "format.hex";

    /// <summary>Base64url text has padding, a wrong alphabet or non-canonical trailing bits.</summary>
    public const string FormatBase64Url = "format.base64url";

    /// <summary>Input is not strict I-JSON (bad syntax, duplicate names, lone surrogates, non-finite numbers).</summary>
    public const string FormatJson = "format.json";

    /// <summary>Signed or hashed JSON is not in RFC 8785 canonical form.</summary>
    public const string FormatCanonical = "format.canonical";

    /// <summary>A JWK or JWKS document is malformed or outside the PoB profile.</summary>
    public const string FormatJwk = "format.jwk";

    /// <summary>A key file is malformed, the wrong curve or too permissive.</summary>
    public const string FormatKey = "format.key";

    /// <summary>A JWS compact string is malformed.</summary>
    public const string JwsFormat = "jws.format";

    /// <summary>A JWS protected header is outside the PoB profile or has the wrong <c>typ</c>.</summary>
    public const string JwsHeader = "jws.header";

    /// <summary>A JWS <c>kid</c> is not in the trusted key set.</summary>
    public const string JwsKid = "jws.kid";

    /// <summary>A JWS signature does not verify.</summary>
    public const string JwsSignature = "jws.signature";

    /// <summary>A compact message or signature is malformed.</summary>
    public const string CompactFormat = "compact.format";

    /// <summary>A compact digest does not match the fields it covers.</summary>
    public const string CompactDigest = "compact.digest";

    /// <summary>A compact signature does not verify or is not low-s.</summary>
    public const string CompactSignature = "compact.signature";

    /// <summary>A tree parameter, hash length or size is invalid.</summary>
    public const string TreeFormat = "tree.format";

    /// <summary>A ledger row is malformed.</summary>
    public const string LedgerFormat = "ledger.format";

    /// <summary>A customer_ref appears more than once.</summary>
    public const string LedgerDuplicate = "ledger.duplicate";

    /// <summary>A customer_ref is not in the ledger.</summary>
    public const string LedgerUnknown = "ledger.unknown";

    /// <summary>The proof is not for this customer and program.</summary>
    public const string ProofAccount = "proof.account";

    /// <summary>The path length does not match the tree size.</summary>
    public const string ProofPathLength = "proof.path_length";

    /// <summary>The leaf index is outside the tree.</summary>
    public const string ProofLeafIndex = "proof.leaf_index";

    /// <summary>A sum along the path exceeds 2^62 - 1.</summary>
    public const string ProofOverflow = "proof.overflow";

    /// <summary>The path does not lead to the committed root hash and sum.</summary>
    public const string ProofRootMatch = "proof.root_match";

    /// <summary>A JSON object does not match its format.</summary>
    public const string FormatSchema = "format.schema";

    /// <summary>A timestamp is not RFC 3339 with whole seconds and an offset.</summary>
    public const string FormatTimestamp = "format.timestamp";

    /// <summary>An escrow bundle does not decrypt or its contents are malformed.</summary>
    public const string EscrowDecrypt = "escrow.decrypt";

    /// <summary>The ledger is too large for one escrow bundle.</summary>
    public const string EscrowTooLarge = "escrow.too_large";

    /// <summary>A publish input does not belong to the program and day.</summary>
    public const string PublishInput = "publish.input";

    /// <summary>An output file already exists. Existing files are never overwritten.</summary>
    public const string PublishExists = "publish.exists";

    /// <summary>The cutoff is in the future or not after the previous one.</summary>
    public const string PublishTime = "publish.time";

    /// <summary>The public program description differs from the published one.</summary>
    public const string PublishProgramChanged = "publish.program_changed";

    /// <summary>The published log does not link together.</summary>
    public const string LogChain = "log.chain";

    /// <summary>A chain address is malformed.</summary>
    public const string FormatAddress = "format.address";

    /// <summary>A public file is missing or cannot be read.</summary>
    public const string PublicFileMissing = "public.missing";

    /// <summary>The chain is not on the allow list.</summary>
    public const string ChainNotAllowed = "chain.not_allowed";

    /// <summary>The chain endpoint cannot be used.</summary>
    public const string ChainRpc = "chain.rpc";

    /// <summary>A contract refused the transaction.</summary>
    public const string ChainRefused = "chain.refused";

    /// <summary>The program is not registered as expected.</summary>
    public const string ChainProgram = "chain.program";

    /// <summary>A witness state or listing does not fit.</summary>
    public const string WitnessState = "witness.state";
}
