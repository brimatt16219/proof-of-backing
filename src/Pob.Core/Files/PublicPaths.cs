using System.Globalization;

namespace Pob.Core.Files;

/// <summary>
/// The public file names of one program, relative to its folder and with forward slashes (spec section 6).
/// </summary>
public static class PublicPaths
{
    /// <summary>The public program description.</summary>
    public const string Program = "program.public.json";

    /// <summary>The fintech's keys.</summary>
    public const string FintechJwks = "keys/fintech.jwks.json";

    /// <summary>A mirror of the bank's keys.</summary>
    public const string BankJwks = "keys/bank.jwks.json";

    /// <summary>The newest checkpoint.</summary>
    public const string LatestCheckpoint = "checkpoints/latest.jws";

    /// <summary>The folder of a program under a public root.</summary>
    public static string ProgramFolder(string programId) => $"programs/{programId}";

    /// <summary>A log entry.</summary>
    public static string Entry(long seq) => string.Create(CultureInfo.InvariantCulture, $"log/entries/{seq}.json");

    /// <summary>A statement.</summary>
    public static string Statement(long seq) => string.Create(CultureInfo.InvariantCulture, $"statements/{seq}.jws");

    /// <summary>A checkpoint.</summary>
    public static string Checkpoint(long seq) => string.Create(CultureInfo.InvariantCulture, $"checkpoints/{seq}.jws");

    /// <summary>A witness co-signature.</summary>
    public static string Cosignature(long seq, string witnessId) => string.Create(CultureInfo.InvariantCulture, $"cosignatures/{seq}/{witnessId}.jws");
}
