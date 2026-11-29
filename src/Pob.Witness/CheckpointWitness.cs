using System.Globalization;
using System.Text;
using Pob.Core;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Core.Log;

namespace Pob.Witness;

/// <summary>What a witness did.</summary>
/// <param name="Seq">The position.</param>
/// <param name="Cosignature">The co-signature as a JWS, or null when refused.</param>
/// <param name="Evidence">Fork evidence, or null.</param>
/// <param name="Detail">Why the witness refused, or empty.</param>
public sealed record WitnessResult(long Seq, string? Cosignature, ForkEvidence? Evidence, string Detail);

/// <summary>
/// Co-signs a program's newest checkpoint if it extends everything co-signed before (spec section 6).
/// </summary>
/// <param name="store">The witness state.</param>
/// <param name="signer">The witness key.</param>
/// <param name="clock">The clock for fork evidence.</param>
/// <param name="saveEvidence">Saves fork evidence. It is called before the fork is remembered, so a crash cannot lose the proof.</param>
public sealed class CheckpointWitness(WitnessStore store, ISigner signer, TimeProvider clock, Action<ForkEvidence> saveEvidence)
{
    /// <summary>Checks the newest checkpoint and co-signs it, or refuses. The state is saved before the co-signature is returned.</summary>
    /// <exception cref="PobException">When the public files are missing or the log does not verify.</exception>
    public async Task<WitnessResult> CosignAsync(IPublicSource source, string programId, CancellationToken cancellationToken)
    {
        var program = ProgramPublic.Parse(await source.ReadAsync(PublicPaths.Program, cancellationToken).ConfigureAwait(false));
        CheckListed(program, programId);
        var keys = Jwks.Parse(Encoding.UTF8.GetString(await source.ReadAsync(PublicPaths.FintechJwks, cancellationToken).ConfigureAwait(false)));
        var latest = SignedCheckpoint.Open(
            Encoding.ASCII.GetString(await source.ReadAsync(PublicPaths.LatestCheckpoint, cancellationToken).ConfigureAwait(false)),
            programId,
            keys);

        var known = store.Find(programId);
        if (known is { ForkDetected: true })
        {
            return new WitnessResult(latest.Payload.Seq, null, null, "A fork was found earlier. Nothing more is co-signed for this program.");
        }
        if (known is not null && await FindForkAsync(source, known, latest, keys, cancellationToken).ConfigureAwait(false) is { } fork)
        {
            saveEvidence(fork);
            store.Save(known with { ForkDetected = true });
            return new WitnessResult(fork.Seq, null, fork, "Two different signed checkpoints exist for the same position.");
        }
        if (known is not null && latest.Payload.Seq < known.Last.Seq)
        {
            return new WitnessResult(latest.Payload.Seq, null, null, Text($"The newest checkpoint is {latest.Payload.Seq}, but {known.Last.Seq} was co-signed before."));
        }

        if (known is null || latest.Payload.Seq > known.Last.Seq)
        {
            var link = await WalkAsync(source, programId, keys, known?.Last, latest.Payload, cancellationToken).ConfigureAwait(false);
            var seen = new SeenCheckpoint(link.Seq, link.EntryHash, latest.Jws);
            store.Save(new WitnessedProgram(programId, link, [.. known?.Seen ?? [], seen], ForkDetected: false));
        }
        var payload = new Cosignature(latest.Payload, store.State.WitnessId).ToCanonicalJson();
        return new WitnessResult(latest.Payload.Seq, PobJws.Sign(JwsTypes.Cosignature, payload, signer), null, string.Empty);
    }

    private static async Task<LogLink> WalkAsync(IPublicSource source, string programId, Jwks keys, LogLink? last, Checkpoint latest, CancellationToken cancellationToken)
    {
        var walker = new LogWalker(source, programId, keys);
        var link = last;
        for (var seq = (last?.Seq ?? -1) + 1; seq <= latest.Seq; seq++)
        {
            link = await walker.ReadAsync(seq, link, cancellationToken).ConfigureAwait(false);
        }
        return link!.EntryHash == latest.EntryHash
            ? link
            : throw new PobException("log.checkpoint", "The newest checkpoint does not match the log.");
    }

    /// <summary>Compares the newest checkpoint, and the published one at every co-signed position, with what was co-signed.</summary>
    private async Task<ForkEvidence?> FindForkAsync(IPublicSource source, WitnessedProgram known, SignedCheckpoint latest, Jwks keys, CancellationToken cancellationToken)
    {
        foreach (var seen in known.Seen.Reverse())
        {
            if (latest.Payload.Seq == seen.Seq && latest.Payload.EntryHash != seen.EntryHash)
            {
                return Evidence(known, seen, latest);
            }
            var file = await source.TryReadAsync(PublicPaths.Checkpoint(seen.Seq), cancellationToken).ConfigureAwait(false);
            if (file is not null && TryOpen(file, known.ProgramId, keys) is { } published && published.Payload.Seq == seen.Seq && published.Payload.EntryHash != seen.EntryHash)
            {
                return Evidence(known, seen, published);
            }
        }
        return null;
    }

    private ForkEvidence Evidence(WitnessedProgram known, SeenCheckpoint first, SignedCheckpoint second) =>
        new(known.ProgramId, first.Seq, store.State.WitnessId, first.Checkpoint, second.Jws, Timestamp.From(clock.GetUtcNow()));

    /// <summary>A checkpoint that is not validly signed proves nothing about the fintech, so it is not evidence.</summary>
    private static SignedCheckpoint? TryOpen(byte[] file, string programId, Jwks keys)
    {
        try
        {
            return SignedCheckpoint.Open(Encoding.ASCII.GetString(file), programId, keys);
        }
        catch (PobException ex) when (ex.Code == "log.checkpoint")
        {
            return null;
        }
    }

    private void CheckListed(ProgramPublic program, string programId)
    {
        if (program.ProgramId != programId)
        {
            throw new PobException(ErrorCodes.WitnessState, $"The public files are for {program.ProgramId}, not {programId}.");
        }
        var listed = program.Witnesses.FirstOrDefault(w => w.WitnessId == store.State.WitnessId);
        if (listed?.Jwks.Find(signer.PublicKey.Thumbprint) is null)
        {
            throw new PobException(ErrorCodes.WitnessState, $"The program does not list witness {store.State.WitnessId} with this key.");
        }
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
