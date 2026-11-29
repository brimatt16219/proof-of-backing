namespace Pob.Core.Formats;

/// <summary>The <c>typ</c> values of PoB JSON objects.</summary>
public static class FormatTypes
{
    /// <summary>Private program configuration.</summary>
    public const string Program = "pob.program";

    /// <summary>Public program description.</summary>
    public const string ProgramPublic = "pob.program-public";

    /// <summary>A bank's agreement to a program registration.</summary>
    public const string ProgramApproval = "pob.program-approval";

    /// <summary>Reconciling items input.</summary>
    public const string ReconcilingItems = "pob.reconciling-items";

    /// <summary>Bank attestation.</summary>
    public const string BankAttestation = "pob.bank-attestation";

    /// <summary>Daily statement.</summary>
    public const string Statement = "pob.statement";

    /// <summary>Inclusion proof.</summary>
    public const string InclusionProof = "pob.inclusion-proof";

    /// <summary>Verification report.</summary>
    public const string VerificationReport = "pob.verification-report";

    /// <summary>Log entry.</summary>
    public const string LogEntry = "pob.log-entry";

    /// <summary>Log checkpoint.</summary>
    public const string Checkpoint = "pob.checkpoint";

    /// <summary>Witness co-signature.</summary>
    public const string Cosignature = "pob.cosignature";

    /// <summary>Fork evidence.</summary>
    public const string ForkEvidence = "pob.fork-evidence";

    /// <summary>Witness state, private.</summary>
    public const string WitnessState = "pob.witness-state";

    /// <summary>Escrow manifest.</summary>
    public const string EscrowManifest = "pob.escrow-manifest";

    /// <summary>Escrow bundle.</summary>
    public const string EscrowBundle = "pob.escrow-bundle";
}

/// <summary>The <c>typ</c> values of JWS protected headers.</summary>
public static class JwsTypes
{
    /// <summary>Bank attestation.</summary>
    public const string Attestation = "pob-attestation+jws";

    /// <summary>Daily statement.</summary>
    public const string Statement = "pob-statement+jws";

    /// <summary>Log checkpoint.</summary>
    public const string Checkpoint = "pob-checkpoint+jws";

    /// <summary>Witness co-signature.</summary>
    public const string Cosignature = "pob-cosignature+jws";
}
