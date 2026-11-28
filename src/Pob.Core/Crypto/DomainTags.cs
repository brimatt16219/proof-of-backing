namespace Pob.Core.Crypto;

/// <summary>
/// ASCII domain-separation tags (spec section 3, "Domain separation"). Each hash input starts with a tag and a zero byte.
/// </summary>
public static class DomainTags
{
    /// <summary>Account commitment.</summary>
    public const string Account = "pob/0.1/acct";

    /// <summary>Per-customer daily salt (HMAC input).</summary>
    public const string Salt = "pob/0.1/salt";

    /// <summary>Customer leaf.</summary>
    public const string Leaf = "pob/0.1/leaf";

    /// <summary>Padding leaf.</summary>
    public const string Pad = "pob/0.1/pad";

    /// <summary>Inner node.</summary>
    public const string Node = "pob/0.1/node";

    /// <summary>Compact bank attestation digest (spec section 6).</summary>
    public const string Attestation = "pob/0.1/attest";

    /// <summary>Compact statement digest (spec section 6).</summary>
    public const string Statement = "pob/0.1/stmt";

    /// <summary>Onchain bank id (spec section 6).</summary>
    public const string Bank = "pob/0.1/bank";

    /// <summary>Bank registration digest (spec section 6).</summary>
    public const string BankRegister = "pob/0.1/bank-register";

    /// <summary>Onchain program id (spec section 6).</summary>
    public const string Program = "pob/0.1/program";

    /// <summary>Program registration digest (spec section 6).</summary>
    public const string ProgramRegister = "pob/0.1/program-register";
}
