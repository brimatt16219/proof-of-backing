using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;

namespace Pob.Core.Log;

/// <summary>A checkpoint whose fintech signature was verified.</summary>
/// <param name="Payload">The checkpoint.</param>
/// <param name="Jws">The signed form.</param>
public sealed record SignedCheckpoint(Checkpoint Payload, string Jws)
{
    /// <summary>Verifies and parses a checkpoint of a program.</summary>
    /// <exception cref="PobException">With the code <c>log.checkpoint</c>.</exception>
    public static SignedCheckpoint Open(string jws, string programId, Jwks fintechKeys)
    {
        var result = PobJws.Verify(jws, JwsTypes.Checkpoint, fintechKeys);
        if (!result.IsValid)
        {
            throw new PobException("log.checkpoint", $"The checkpoint is not valid: {result.Detail}");
        }
        Checkpoint payload;
        try
        {
            payload = Checkpoint.Parse(result.Payload);
        }
        catch (PobException ex)
        {
            throw new PobException("log.checkpoint", $"The checkpoint is malformed: {ex.Message}", ex);
        }
        return payload.ProgramId == programId
            ? new SignedCheckpoint(payload, jws)
            : throw new PobException("log.checkpoint", "The checkpoint is for another program.");
    }
}

/// <summary>Checks fork evidence: two validly signed checkpoints for one position that disagree.</summary>
public static class ForkEvidenceCheck
{
    /// <summary>Returns null when the evidence proves a fork, otherwise the reason it does not.</summary>
    public static string? Check(ForkEvidence evidence, Jwks fintechKeys)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        try
        {
            var first = SignedCheckpoint.Open(evidence.FirstCheckpoint, evidence.ProgramId, fintechKeys).Payload;
            var second = SignedCheckpoint.Open(evidence.SecondCheckpoint, evidence.ProgramId, fintechKeys).Payload;
            if (first.Seq != evidence.Seq || second.Seq != evidence.Seq)
            {
                return "The checkpoints are for another position.";
            }
            return first.EntryHash == second.EntryHash ? "Both checkpoints name the same log entry." : null;
        }
        catch (PobException ex)
        {
            return ex.Message;
        }
    }
}

/// <summary>Counts witness co-signatures (spec section 6).</summary>
public static class WitnessQuorum
{
    /// <summary>
    /// Counts known witnesses with a valid co-signature of exactly this checkpoint. Witnesses that share a key count once.
    /// </summary>
    /// <param name="checkpoint">The verified checkpoint.</param>
    /// <param name="witnesses">The witnesses the verifier knows.</param>
    /// <param name="cosignatures">Co-signatures as JWS compact strings, by witness id.</param>
    public static int Count(Checkpoint checkpoint, IEnumerable<ProgramWitness> witnesses, IReadOnlyDictionary<string, string> cosignatures)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(witnesses);
        ArgumentNullException.ThrowIfNull(cosignatures);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var witness in witnesses)
        {
            if (cosignatures.TryGetValue(witness.WitnessId, out var jws) && SigningKey(checkpoint, witness, jws) is { } kid)
            {
                keys.Add(kid);
            }
        }
        return keys.Count;
    }

    /// <summary>
    /// Counts known witnesses with a valid co-signature of exactly this checkpoint, when it is not known which co-signature is whose.
    /// </summary>
    /// <param name="checkpoint">The verified checkpoint.</param>
    /// <param name="witnesses">The witnesses the verifier knows.</param>
    /// <param name="cosignatures">Co-signatures as JWS compact strings.</param>
    public static int Count(Checkpoint checkpoint, IEnumerable<ProgramWitness> witnesses, IReadOnlyList<string> cosignatures)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(witnesses);
        ArgumentNullException.ThrowIfNull(cosignatures);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var witness in witnesses)
        {
            keys.UnionWith(cosignatures.Select(jws => SigningKey(checkpoint, witness, jws)).OfType<string>().Take(1));
        }
        return keys.Count;
    }

    private static string? SigningKey(Checkpoint checkpoint, ProgramWitness witness, string jws)
    {
        var result = PobJws.Verify(jws, JwsTypes.Cosignature, witness.Jwks);
        if (!result.IsValid)
        {
            return null;
        }
        var expected = new Cosignature(checkpoint, witness.WitnessId).ToCanonicalJson();
        return result.Payload.AsSpan().SequenceEqual(expected) ? result.Kid : null;
    }
}
